import unittest, uuid
from datetime import datetime, timezone
from types import SimpleNamespace
from test_daily_operations import job, Context, options
from activity_calendar import parse, blocked, CHINA
import daily_runtime as d

def windows():
    row = '<shelfTime>2026/12/04-00:00:00</shelfTime><underTime>2026/12/13-23:59:59</underTime>'
    return parse(f'<a><r><id>8</id>{row}<week>0;1;2;3;4;5;6</week></r><r><id>451</id><name>周末双倍</name>{row}<week>0;6;5</week></r></a>',
                 '<i><r><name>btn_hhxb</name><content>航海寻宝</content><isClose>0</isClose><activityId>8</activityId></r></i>')

class CalendarTests(unittest.TestCase):
    def test_days(self):
        w=windows()
        for day in (4,5,6,7,12,13,19):
            now=datetime(2026,12,day,tzinfo=CHINA)
            self.assertEqual(blocked(w,'sailing',now) is None,day in (5,6,12,13))
            self.assertEqual(blocked(w,'weekend-buff',now) is None,day in (4,5,6,12,13))
        self.assertIsNone(blocked(w,'sailing',datetime(2026,12,4,16,tzinfo=timezone.utc)))
        self.assertIsNone(blocked(w,'sailing',datetime(2026,12,13,23,59,59,tzinfo=CHINA)))
    def test_missing(self):
        self.assertEqual(blocked({},'maze')[0],'StateUnverified')
        self.assertIsNone(blocked({},'arena'))
    def test_closed_no_submit(self):
        c=Context()
        c.session=SimpleNamespace(activity_windows=windows())
        j=job('BTN-370062319','action',ctx=c,options=options(count=3))
        j.prepare()
        from unittest.mock import patch
        with patch('activity_calendar.datetime') as dt:
            dt.now.return_value=datetime(2026,12,19,tzinfo=CHINA)
            result=j.execute(0,str(uuid.uuid4()))
        self.assertEqual((result['status'],result['outcome'],c.calls),('rejected','NotOpen',[]))
        self.assertIn('结束',result['detail'])
    def test_reason(self):
        events=[]
        s=SimpleNamespace(selected=1,daily_scene={'curRecord':{'_id':'x'}},
            connection=SimpleNamespace(request=lambda *_:{'code':500,'msg':'当前未开放'}),
            daily_tasks=SimpleNamespace(trace=lambda _,**kw:events.append(kw)))
        with self.assertRaises(d.Condition) as err:d.Context(s).query('test',{})
        self.assertEqual(err.exception.outcome,'NotOpen')
        self.assertIn('未开放',events[0]['reason'])
        self.assertEqual(err.exception.detail,events[0]['reason'])
