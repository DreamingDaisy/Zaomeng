/*
 * Official-site bridge for the app-owned visible WebView2 page.
 * Install only in the app-owned, visible top-level official game page after
 * NavigationCompleted. Host must replace the nonce literal with a fresh value.
 * This is an official-site game-login compatibility bridge, not a registered
 * QQ/WeChat OAuth client. No cookie, password, provider token, or storage APIs.
 */
(() => {
  'use strict';
  const NONCE = '__REPLACE_WITH_HOST_GENERATED_NONCE__';
  const CHANNEL = 'zm4-official-game-login-v1';
  const EXPECTED_ORIGIN = 'https://www.4399.com';
  const EXPECTED_PATH = '/flash/zmhj.htm';
  if (window !== window.top || location.origin !== EXPECTED_ORIGIN ||
      location.pathname !== EXPECTED_PATH || location.search || location.hash) return false;
  if (!window.chrome?.webview || !window.UniLogin) return false;
  if (window.Zm4OfficialGameBridge) return true;

  let inFlight = false;
  let disposed = false;
  const emit = (type, requestId, payload) => {
    if (disposed || location.origin !== EXPECTED_ORIGIN ||
        location.pathname !== EXPECTED_PATH || location.search || location.hash) return;
    window.chrome.webview.postMessage({
      channel: CHANNEL, nonce: NONCE, type, requestId, payload
    });
  };
  const profile = () => {
    const u = window.UniLogin;
    const rawUid = u.getUid?.();
    const uid = String(rawUid ?? '');
    const userName = String(u.getUname?.() ?? '');
    if (!/^[1-9][0-9]*$/.test(uid) || !userName) return null;
    // getDisplayName() returns HTML. Use the text getter instead.
    return {
      uid, userName,
      displayName: String(u.getDisplayNameText?.() ?? ''),
      loginType: String(u.getUserLoginType?.() ?? '')
    };
  };
  const readProfile = (requestId = null) => {
    const p = profile();
    emit('platform-profile', requestId, { loggedIn: !!p, profile: p });
    return !!p;
  };

  // Called only following the user's explicit native "Authorize game" click.
  // Never call this from a login callback, timer, navigation, or document load.
  const authorizeGame = async requestId => {
    if (disposed) return false;
    if (typeof requestId !== 'string' || !requestId || requestId.length > 128)
      return false;
    if (inFlight) {
      emit('game-auth-error', requestId, { code: 'already-in-progress' });
      return false;
    }
    if (document.visibilityState !== 'visible') {
      emit('game-auth-error', requestId, { code: 'official-page-not-visible' });
      return false;
    }
    const p = profile();
    if (!p) {
      emit('game-auth-error', requestId, { code: 'manual-login-required' });
      return false;
    }
    inFlight = true;
    const abort = new AbortController();
    const timeout = setTimeout(() => abort.abort(), 20000);
    try {
      const response = await fetch('https://save.api.4399.com/?ac=user_auth', {
        method: 'POST', credentials: 'include', mode: 'cors',
        body: new URLSearchParams({
          gameId: '100036512', userId: p.uid, userName: p.userName
        }),
        // Let the browser set the safelisted form Content-Type.
        // Do not add JSON, Authorization, Origin, Cookie, or custom headers.
        signal: abort.signal
      });
      if (!response.ok) throw new Error('http-error');
      const token = await response.text();
      if (!token || /^\s*Error:/i.test(token)) {
        emit('game-auth-error', requestId, { code: 'official-authorization-rejected' });
        return false;
      }
      // A page replacement must not be misclassified as a token response.
      // Token grammar is not documented; do not invent a JWT/hex assumption.
      if (!token.trim() || /[\u0000-\u001f\u007f]/.test(token) ||
          token.length > 16384 || /<\s*(?:!doctype|html|script)\b/i.test(token))
        throw new Error('unexpected-response');
      const current = profile();
      if (!current || current.uid !== p.uid || current.userName !== p.userName) {
        emit('game-auth-error', requestId, { code: 'platform-account-changed' });
        return false;
      }
      // This is a game-scoped authorization response. It does not establish
      // a game session until the game's gate/connector accepts it.
      emit('game-auth-response', requestId, { profile: p, gameId: '100036512', token, userAgent: navigator.userAgent });
      return true;
    } catch (error) {
      emit('game-auth-error', requestId, {
        code: error?.name === 'AbortError' ? 'timeout' : 'network-or-response-error'
      });
      return false;
    } finally {
      clearTimeout(timeout);
      inFlight = false;
    }
  };

  // Current ucenter.js calls these with (displayNameHtml, showDiv), despite
  // the outer page's misleading loginCallback(uid, displayName) parameter names.
  // Preserve all arguments, original return behavior, and original callbacks.
  const props = window.unionLoginProps;
  const originals = [];
  if (props) {
    for (const key of ['__loginCallback', '__regCallback', '__logoutCallback']) {
      if (typeof props[key] !== 'function') continue;
      const original = props[key];
      const wrapper = function (...args) {
        try { return original.apply(this, args); }
        finally { queueMicrotask(() => readProfile(null)); }
      };
      props[key] = wrapper;
      originals.push({ key, original, wrapper });
    }
  }
  const dispose = () => {
    disposed = true;
    for (const { key, original, wrapper } of originals)
      if (props[key] === wrapper) props[key] = original;
  };
  Object.defineProperty(window, 'Zm4OfficialGameBridge', {
    value: Object.freeze({ readProfile, authorizeGame, dispose }),
    configurable: true
  });
  emit('bridge-ready', null, { contractVersion: 1 });
  readProfile(null);
  return true;
})();
