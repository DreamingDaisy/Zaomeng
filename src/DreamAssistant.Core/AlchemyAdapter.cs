using System.Text.Json;

namespace DreamAssistant.Core;

public sealed partial class OfficialGameAccountAdapter
{
    public async Task<AlchemyTurn> PlayAlchemyAsync(GameAccountIdentity account, GameSaveKey save, string operation,
        int position, CancellationToken cancellation)
    {
        if (operation is not ("practice" or "free" or "resume" or "move" or "finish") ||
            operation == "move" && !AlchemyTurn.Playable(position)) throw new InvalidOperationException("炼丹操作无效。");
        await operations.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var worker = RequireWorker(account);
            if (ReadState().Selected?.Key != save) throw new InvalidOperationException("存档已变化。");
            var fields = new Dictionary<string,object?> { ["operation"] = operation };
            if (operation == "move") fields["position"] = position;
            var reply = await RequestAsync(worker, "alchemy", fields, cancellation).ConfigureAwait(false);
            if (reply.ValueKind!=JsonValueKind.Object || !reply.TryGetProperty("scoreKnown",out var known) ||
                known.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                known.GetBoolean() && !reply.TryGetProperty("score",out _)) throw InvalidResponse();
            var turn = reply.Deserialize<AlchemyTurn>(JsonFormat.Options);
            if (turn == null || turn.Score < 0 || turn.Reward < 0 || turn.RewardBefore<0 || turn.Cells == null ||
                turn.Status is not ("playing" or "ended" or "no-free" or "no-game" or "resume-required" or "rejected" or "unknown" or "illegal") ||
                turn.Status!="ended" && turn.Reward!=null ||
                turn.Status == "playing" && (turn.Cells.Length != 42 || turn.Cells.Any(v=>v is < -1 or > 9) ||
                turn.Next is < 1 or > 9 || turn.Water is < 0 or > 3 || turn.RemainingMs is < 0 or > 300000))
                throw InvalidResponse();
            return turn;
        }
        catch (JsonException) { throw InvalidResponse(); }
        catch (OperationCanceledException) { StopWorker(); throw; }
        finally { operations.Release(); }
    }
}
