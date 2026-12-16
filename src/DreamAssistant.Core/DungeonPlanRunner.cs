using System.Text.Json;

namespace DreamAssistant.Core;

public sealed record ExecutableDungeon(uint ControlId, int MapId, string Name, bool DoNotClear = true, int StaminaCost = 0, int[]? ContinuationMaps = null, int ReserveStamina = 0, int QuotaLimit = 0, string? QuotaPool = null, int QuotaGameId = 0, int[]? PreparationMaps = null, int OwnQuotaLimit = 0, string QuotaPeriod = "daily", int SpecialEntranceId = 0, string? RouteLabel = null, string ExecutionCategory = "standard", string ActivityOperation = "", int MinimumDelayMs = 0, bool AllowActivityItems = false, bool AllowPointCurrency = false, int PointBudgetRemaining = 0, int ExpectedPointCost = 0);
public static class DungeonExecutionCatalog
{
    // Pre-0.13.1 builds settled only the entry of these six maps.
    public static bool HadMissingBossPhase(string name) => name is "噩梦通冥铁索" or "噩梦岁暮荒园" or "噩梦彼岸花海" or "噩梦九泉" or "噩梦幽都鬼城" or "噩梦伏龙宝树";
    // IDs, phase chains and costs are cross-checked against the original
    // worker/wrapper and public Dungeon.xml. Continuations are not UI tasks.
    public static readonly IReadOnlyList<ExecutableDungeon> Maps = Array.AsReadOnly(new[] {
        new ExecutableDungeon(369394274,1,"玄武门"),
        new ExecutableDungeon(369394275,2,"朱雀街"),
        new ExecutableDungeon(369394276,3,"未央宫"),
        new ExecutableDungeon(369394277,4,"九华山麓"),
        new ExecutableDungeon(369394278,5,"双溪寺"),
        new ExecutableDungeon(369394279,6,"神光金岭"),
        new ExecutableDungeon(369394280,7,"普陀山脚"),
        new ExecutableDungeon(369394281,8,"九龙宝殿"),
        new ExecutableDungeon(369394282,9,"法华灵洞"),
        new ExecutableDungeon(369394283,10,"峨眉山道"),
        new ExecutableDungeon(369394284,11,"清音阁"),
        new ExecutableDungeon(369394285,12,"金顶云海"),
        new ExecutableDungeon(369394286,13,"五台山口"),
        new ExecutableDungeon(369394287,14,"锦绣峰"),
        new ExecutableDungeon(369394288,15,"万佛朝阁"),
        new ExecutableDungeon(369394273,16,"冥海"),
        new ExecutableDungeon(369394289,17,"金沙村"),
        new ExecutableDungeon(369394290,18,"百仙园"),
        new ExecutableDungeon(369394291,19,"傲来国"),
        new ExecutableDungeon(369394292,20,"花果山"),
        new ExecutableDungeon(369394293,21,"水帘洞"),
        new ExecutableDungeon(369394294,22,"桃花谷"),
        new ExecutableDungeon(369394295,23,"蝙蝠窟"),
        new ExecutableDungeon(369394296,24,"七星洞"),
        new ExecutableDungeon(369394297,25,"万妖穴"),
        new ExecutableDungeon(369394298,26,"琉璃宫"),
        new ExecutableDungeon(369394299,27,"金玉宫"),
        new ExecutableDungeon(369394300,28,"浮天台"),
        new ExecutableDungeon(369394301,29,"云川"),
        new ExecutableDungeon(369394302,30,"苍梧渊"),
        new ExecutableDungeon(369394303,31,"寒山坡"),
        new ExecutableDungeon(369394304,32,"冻天"),
        new ExecutableDungeon(369394305,33,"蜃楼城"),
        new ExecutableDungeon(369394306,34,"幻境阁"),
        new ExecutableDungeon(369394307,35,"壶中洞天"),
        new ExecutableDungeon(369394308,36,"夙夜径"),
        new ExecutableDungeon(369394309,37,"太虚星河"),
        new ExecutableDungeon(369394310,38,"钟晷极地"),
        new ExecutableDungeon(369394311,39,"星域"),
        new ExecutableDungeon(369394312,40,"凌云渡"),
        new ExecutableDungeon(369394313,41,"蓝毗尼园"),
        new ExecutableDungeon(369394314,42,"菩提道场"),
        new ExecutableDungeon(369394315,43,"七叶树窟"),
        new ExecutableDungeon(369394316,44,"寒暑水"),
        new ExecutableDungeon(369394317,45,"幕山"),
        new ExecutableDungeon(369394318,46,"不周山"),
        new ExecutableDungeon(369394321,47,"孤魂岭"),
        new ExecutableDungeon(369394322,48,"通冥铁索"),
        new ExecutableDungeon(369394323,49,"播冢山巅"),
        new ExecutableDungeon(369394324,50,"罗浮山"),
        new ExecutableDungeon(369394320,51,"岁暮荒园"),
        new ExecutableDungeon(369394319,52,"梦影寺"),
        new ExecutableDungeon(370598862,53,"抱犊山"),
        new ExecutableDungeon(370848648,54,"彼岸花海"),
        new ExecutableDungeon(370907613,55,"往生路"),
        new ExecutableDungeon(371299678,56,"罗酆谷"),
        new ExecutableDungeon(371299752,57,"九泉"),
        new ExecutableDungeon(371303256,58,"业火莲台"),
        new ExecutableDungeon(371570131,59,"桃止山"),
        new ExecutableDungeon(371683240,60,"幽都鬼城"),
        new ExecutableDungeon(371755021,61,"万世冥阁"),
        new ExecutableDungeon(372052373,62,"血河池"),
        new ExecutableDungeon(372339825,63,"天禄金山"),
        new ExecutableDungeon(372446654,64,"伏龙宝树"),
        new ExecutableDungeon(372506302,65,"金蟾宝宫"),
        new ExecutableDungeon(369394331,300,"噩梦苍梧渊", StaminaCost: 60),
        new ExecutableDungeon(369394332,310,"噩梦寒山坡", StaminaCost: 60),
        new ExecutableDungeon(369394333,320,"噩梦冻天", StaminaCost: 60),
        new ExecutableDungeon(369394334,330,"噩梦蜃楼城", StaminaCost: 60),
        new ExecutableDungeon(369394335,340,"噩梦幻境阁", StaminaCost: 60),
        new ExecutableDungeon(369394336,350,"噩梦壶中洞天", StaminaCost: 60),
        new ExecutableDungeon(369394337,360,"噩梦夙夜径", StaminaCost: 60),
        new ExecutableDungeon(369394338,370,"噩梦太虚星河", StaminaCost: 60),
        new ExecutableDungeon(369394339,380,"噩梦钟晷极地", StaminaCost: 60),
        new ExecutableDungeon(369394340,400,"噩梦凌云渡", StaminaCost: 60),
        new ExecutableDungeon(369394341,410,"噩梦蓝毗尼园", StaminaCost: 60),
        new ExecutableDungeon(369394342,420,"噩梦菩提道场", StaminaCost: 60),
        new ExecutableDungeon(369394343,430,"噩梦七叶树窟", StaminaCost: 60),
        new ExecutableDungeon(369394344,440,"噩梦寒暑水", StaminaCost: 60),
        new ExecutableDungeon(369394345,450,"噩梦幕山", StaminaCost: 60),
        new ExecutableDungeon(369394346,460,"噩梦不周山", StaminaCost: 60, ContinuationMaps: [461]),
        new ExecutableDungeon(369394349,500,"噩梦孤魂岭", StaminaCost: 60),
        new ExecutableDungeon(369394350,501,"噩梦通冥铁索", StaminaCost: 60, ContinuationMaps: [10260]),
        new ExecutableDungeon(369394351,502,"噩梦播冢山巅", StaminaCost: 60),
        new ExecutableDungeon(369394352,503,"噩梦罗浮山", StaminaCost: 60),
        new ExecutableDungeon(369394348,504,"噩梦岁暮荒园", StaminaCost: 60, ContinuationMaps: [10300]),
        new ExecutableDungeon(369394347,505,"噩梦梦影寺", StaminaCost: 60),
        new ExecutableDungeon(370717286,506,"噩梦抱犊山", StaminaCost: 60),
        new ExecutableDungeon(370907630,507,"噩梦彼岸花海", StaminaCost: 60, ContinuationMaps: [10350]),
        new ExecutableDungeon(370954640,508,"噩梦往生路", StaminaCost: 60),
        new ExecutableDungeon(371299693,509,"噩梦罗酆谷", StaminaCost: 60),
        new ExecutableDungeon(371300308,510,"噩梦九泉", StaminaCost: 60, ContinuationMaps: [10360]),
        new ExecutableDungeon(371303259,511,"噩梦业火莲台", StaminaCost: 60),
        new ExecutableDungeon(371611758,512,"噩梦桃止山", StaminaCost: 60),
        new ExecutableDungeon(371713336,513,"噩梦幽都鬼城", StaminaCost: 60, ContinuationMaps: [10390]),
        new ExecutableDungeon(371784534,514,"噩梦万世冥阁", StaminaCost: 60),
        new ExecutableDungeon(372052421,515,"噩梦血河池", StaminaCost: 120, ContinuationMaps: [516]),
        new ExecutableDungeon(372399749,600,"噩梦天禄金山", StaminaCost: 60),
        new ExecutableDungeon(372506273,601,"噩梦伏龙宝树", StaminaCost: 60, ContinuationMaps: [10400]),
        new ExecutableDungeon(372506494,602,"噩梦金蟾宝宫", StaminaCost: 60),
        new ExecutableDungeon(369431643,2068,"两只老虎", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431644,2069,"天河双鱼", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431645,2070,"千年守望", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431646,2116,"千年守望[主题币]", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431647,2071,"水火不容", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431648,2072,"兄妹齐心", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431649,2073,"九死一生", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431650,2117,"九死一生[主题币]", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431651,2074,"阴魂不散", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431652,2075,"怒目邪猴", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431653,2076,"手足情深", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431654,2118,"手足情深[主题币]", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431655,2077,"妖僧父子", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431656,2078,"坠道仙童", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431657,2079,"千丝百眼", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369431658,2119,"千丝百眼[主题币]", QuotaLimit: 3, QuotaPool: "quota:2068,2069,2070,2071,2072,2073,2074,2075,2076,2077,2078,2079,2116,2117,2118,2119"),
        new ExecutableDungeon(369413932,6021,"宝珠地藏", QuotaLimit: 3, QuotaPool: "quota:6021,6022,6023,6024,6025"),
        new ExecutableDungeon(369413933,6022,"宝印地藏", QuotaLimit: 3, QuotaPool: "quota:6021,6022,6023,6024,6025"),
        new ExecutableDungeon(371026611,6023,"日光地藏", QuotaLimit: 3, QuotaPool: "quota:6021,6022,6023,6024,6025"),
        new ExecutableDungeon(371303693,6024,"檀陀地藏", QuotaLimit: 3, QuotaPool: "quota:6021,6022,6023,6024,6025"),
        new ExecutableDungeon(371843663,6025,"持地地藏", QuotaLimit: 3, QuotaPool: "quota:6021,6022,6023,6024,6025"),
        new ExecutableDungeon(372506493,6026,"金刚虚空藏", QuotaLimit: 3, QuotaPool: "quota:6026"),
        new ExecutableDungeon(369432858,6002,"坐鹿罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432859,6003,"欢喜罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432861,6004,"举钵罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432860,6005,"托塔罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432862,6006,"静坐罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432863,6007,"过江罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432864,6008,"布袋罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432865,6009,"骑象罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432866,6010,"芭蕉罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432867,6011,"看门罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432868,6012,"降龙罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432869,6013,"伏虎罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432870,6014,"探手罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432871,6015,"长眉罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432872,6016,"沉思罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432873,6017,"笑狮罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432874,6018,"挖耳罗汉", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432875,6102,"坐鹿罗汉2阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432876,6103,"欢喜罗汉2阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432879,6104,"举钵罗汉2阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432880,6105,"托塔罗汉2阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432881,6106,"静坐罗汉2阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432882,6107,"过江罗汉2阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432883,6108,"布袋罗汉2阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432884,6111,"看门罗汉2阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432885,6113,"伏虎罗汉2阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369432886,6213,"伏虎罗汉3阶", QuotaLimit: 3, QuotaPool: "quota:6001", QuotaGameId: 6001),
        new ExecutableDungeon(369433209,2008,"蟾之地狱", QuotaLimit: 5, QuotaPool: "quota:2007", QuotaGameId: 2007, PreparationMaps: [2007], OwnQuotaLimit: 0),
        new ExecutableDungeon(369433210,2009,"蛛之地狱", QuotaLimit: 5, QuotaPool: "quota:2007", QuotaGameId: 2007, PreparationMaps: [2007], OwnQuotaLimit: 0),
        new ExecutableDungeon(369433211,2010,"蝎之地狱", QuotaLimit: 5, QuotaPool: "quota:2007", QuotaGameId: 2007, PreparationMaps: [2007], OwnQuotaLimit: 0),
        new ExecutableDungeon(369433212,2011,"蚣之地狱", QuotaLimit: 5, QuotaPool: "quota:2007", QuotaGameId: 2007, PreparationMaps: [2007], OwnQuotaLimit: 0),
        new ExecutableDungeon(369433213,2012,"蛇之地狱", QuotaLimit: 5, QuotaPool: "quota:2007", QuotaGameId: 2007, PreparationMaps: [2007], OwnQuotaLimit: 0),
        new ExecutableDungeon(369433306,2023,"转轮地域+转轮王", QuotaLimit: 5, QuotaPool: "quota:2007", QuotaGameId: 2007, PreparationMaps: [2007], OwnQuotaLimit: 1),
        new ExecutableDungeon(370391366,90001,"镜域 · 逆星台[神域石]", StaminaCost: 0, QuotaLimit: 10, QuotaPool: "quota:90001,90002,90003,90004,90005,90006,90007,90008,90009,90010,90011,90012", QuotaPeriod: "weekly"),
        new ExecutableDungeon(370391385,90008,"镜域 · 厄夜地宫[神域石]", StaminaCost: 0, QuotaLimit: 10, QuotaPool: "quota:90001,90002,90003,90004,90005,90006,90007,90008,90009,90010,90011,90012", QuotaPeriod: "weekly"),
        new ExecutableDungeon(370391365,90012,"镜域 · 云水镜[高级神域石]", StaminaCost: 0, QuotaLimit: 10, QuotaPool: "quota:90001,90002,90003,90004,90005,90006,90007,90008,90009,90010,90011,90012", QuotaPeriod: "weekly"),
        new ExecutableDungeon(369431322,9001,"九佑 · 逆星台[魂珏]", StaminaCost: 120),
        new ExecutableDungeon(369431321,9002,"九佑 · 碧落海[魂锥+魂环]", StaminaCost: 120, ContinuationMaps: [9003]),
        new ExecutableDungeon(369431320,9004,"九佑 · 浩瀚舍沙[魂铃]", StaminaCost: 120),
        new ExecutableDungeon(369431326,9005,"湮灭 · 曼陀罗崖[魂珏]", StaminaCost: 120, ContinuationMaps: [9006]),
        new ExecutableDungeon(369431325,9007,"湮灭 · 无极深渊[魂锥+魂环]", StaminaCost: 120, ContinuationMaps: [9008]),
        new ExecutableDungeon(369431324,9009,"湮灭 · 厄夜地宫[魂铃]", StaminaCost: 120, ContinuationMaps: [9011]),
        new ExecutableDungeon(369431332,9012,"永生 · 神域金木[魂珏]", StaminaCost: 120, ContinuationMaps: [9013]),
        new ExecutableDungeon(369431331,9014,"永生 · 永生泉[魂锥]", StaminaCost: 120, ContinuationMaps: [9015]),
        new ExecutableDungeon(369431328,9014,"永生 · 永生泉[魂环]", StaminaCost: 120, ContinuationMaps: [9016]),
        new ExecutableDungeon(369431330,9017,"永生 · 云水镜[魂铃]", StaminaCost: 120, ContinuationMaps: [9018]),
        new ExecutableDungeon(372446793,45,"幕山 [摩多材料]", SpecialEntranceId: 372446793, ExecutionCategory: "materials", RouteLabel: "幕山"),
        new ExecutableDungeon(372446792,49,"播冢山巅[无冥材料]", SpecialEntranceId: 372446792, ExecutionCategory: "materials", RouteLabel: "播冢山巅"),
        new ExecutableDungeon(372446791,52,"梦影寺[间仟材料]", SpecialEntranceId: 372446791, ExecutionCategory: "materials", RouteLabel: "梦影寺"),
        new ExecutableDungeon(372446790,55,"往生路[那刹材料]", SpecialEntranceId: 372446790, ExecutionCategory: "materials", RouteLabel: "往生路"),
        new ExecutableDungeon(372446787,58,"业火莲台[洛湮材料]", SpecialEntranceId: 372446787, ExecutionCategory: "materials", RouteLabel: "业火莲台"),
        new ExecutableDungeon(372446788,61,"万世冥阁[迦岚材料]", SpecialEntranceId: 372446788, ExecutionCategory: "materials", RouteLabel: "万世冥阁"),
        new ExecutableDungeon(372446789,63,"天禄金山[贪妄材料]", SpecialEntranceId: 372446789, ExecutionCategory: "materials", RouteLabel: "天禄金山"),
        new ExecutableDungeon(372446796,31,"奢天第二心法武器", SpecialEntranceId: 372446796, ExecutionCategory: "second-art", RouteLabel: "寒山坡 → 寒山隐藏", ContinuationMaps: [1016]),
        new ExecutableDungeon(372446797,1017,"帝空第二心法武器", SpecialEntranceId: 372446797, ExecutionCategory: "second-art", RouteLabel: "幻境阁隐藏 → 幻境阁", ContinuationMaps: [34]),
        new ExecutableDungeon(372446798,1019,"烛时第二心法武器", SpecialEntranceId: 372446798, ExecutionCategory: "second-art", RouteLabel: "太虚星河隐藏 → 太虚星河", ContinuationMaps: [37]),
        new ExecutableDungeon(372446799,48,"无冥第二心法武器", SpecialEntranceId: 372446799, ExecutionCategory: "second-art", RouteLabel: "通冥铁索 → 通冥铁索隐藏-BOSS", ContinuationMaps: [1027]),
        new ExecutableDungeon(372446800,51,"间仟第二心法武器", SpecialEntranceId: 372446800, ExecutionCategory: "second-art", RouteLabel: "岁暮荒园 → 岁暮荒园隐藏-BOSS", ContinuationMaps: [1031]),
        new ExecutableDungeon(372446801,54,"那刹第二心法武器", SpecialEntranceId: 372446801, ExecutionCategory: "second-art", RouteLabel: "彼岸花海 → 叶妖沙华-BOSS", ContinuationMaps: [1036]),
        new ExecutableDungeon(372446802,57,"洛湮第二心法武器", SpecialEntranceId: 372446802, ExecutionCategory: "second-art", RouteLabel: "九泉 → 九渊鬼王-BOSS", ContinuationMaps: [1041]),
        new ExecutableDungeon(372446803,60,"迦岚第二心法武器", SpecialEntranceId: 372446803, ExecutionCategory: "second-art", RouteLabel: "幽都鬼城 → 幽冥鬼子-BOSS", ContinuationMaps: [1045]),
        new ExecutableDungeon(372446804,64,"贪妄第二心法武器", SpecialEntranceId: 372446804, ExecutionCategory: "second-art", RouteLabel: "伏龙宝树 → 魔将百臂-BOSS", ContinuationMaps: [1050]),
        new ExecutableDungeon(369432056,2001,"冰封层", SpecialEntranceId: 369432056, ExecutionCategory: "mount", RouteLabel: "悲鸣冰川·冰封层 → 悲鸣冰川2 → 悲鸣冰川3 → 悲鸣冰川4", ContinuationMaps: [2004,2005,2006], QuotaLimit: 3, QuotaPool: "quota:2001,2132", QuotaGameId: 2001),
        new ExecutableDungeon(369432057,2026,"水岩层", SpecialEntranceId: 369432057, ExecutionCategory: "mount", RouteLabel: "悲鸣冰川·水岩层 → 悲鸣冰川6 → 悲鸣冰川7 → 悲鸣冰川8", ContinuationMaps: [2028,2031,2032], QuotaLimit: 3, QuotaPool: "quota:2026,2133", QuotaGameId: 2026),
        new ExecutableDungeon(369432058,2044,"熔岩层", SpecialEntranceId: 369432058, ExecutionCategory: "mount", RouteLabel: "悲鸣冰川·熔岩层 → 悲鸣冰川9-2 → 悲鸣冰川9-3 → 悲鸣冰川9-4", ContinuationMaps: [2045,2047,2048], QuotaLimit: 3, QuotaPool: "quota:2044,2134", QuotaGameId: 2044),
        new ExecutableDungeon(369432059,2094,"沙底层", SpecialEntranceId: 369432059, ExecutionCategory: "mount", RouteLabel: "沙底层 → 枯月流沙1boss", ContinuationMaps: [2095], QuotaLimit: 3, QuotaPool: "quota:2094,2096,2098,2100", QuotaGameId: 2094),
        new ExecutableDungeon(369432060,2096,"沙暴层", SpecialEntranceId: 369432060, ExecutionCategory: "mount", RouteLabel: "沙暴层 → 枯月流沙2boss", ContinuationMaps: [2097], QuotaLimit: 3, QuotaPool: "quota:2094,2096,2098,2100", QuotaGameId: 2096),
        new ExecutableDungeon(369432061,2098,"寒沙层", SpecialEntranceId: 369432061, ExecutionCategory: "mount", RouteLabel: "寒沙层 → 枯月流沙3boss", ContinuationMaps: [2099], QuotaLimit: 3, QuotaPool: "quota:2094,2096,2098,2100", QuotaGameId: 2098),
        new ExecutableDungeon(369432062,2100,"流沙层", SpecialEntranceId: 369432062, ExecutionCategory: "mount", RouteLabel: "流沙层 → 枯月流沙4boss", ContinuationMaps: [2101], QuotaLimit: 3, QuotaPool: "quota:2094,2096,2098,2100", QuotaGameId: 2100),
        new ExecutableDungeon(369432063,2102,"藤蔓层", SpecialEntranceId: 369432063, ExecutionCategory: "mount", RouteLabel: "藤蔓层 → 藤蔓1boss", ContinuationMaps: [2103], QuotaLimit: 3, QuotaPool: "quota:2102,2104,2106,2108", QuotaGameId: 2102),
        new ExecutableDungeon(369432064,2104,"毒雾层", SpecialEntranceId: 369432064, ExecutionCategory: "mount", RouteLabel: "毒雾层 → 毒雾2boss", ContinuationMaps: [2105], QuotaLimit: 3, QuotaPool: "quota:2102,2104,2106,2108", QuotaGameId: 2104),
        new ExecutableDungeon(369432065,2106,"沼泽层", SpecialEntranceId: 369432065, ExecutionCategory: "mount", RouteLabel: "沼泽层 → 沼泽3boss", ContinuationMaps: [2107], QuotaLimit: 3, QuotaPool: "quota:2102,2104,2106,2108", QuotaGameId: 2106),
        new ExecutableDungeon(369432066,2108,"鬼火层", SpecialEntranceId: 369432066, ExecutionCategory: "mount", RouteLabel: "鬼火层 → 鬼火4boss", ContinuationMaps: [2109], QuotaLimit: 3, QuotaPool: "quota:2102,2104,2106,2108", QuotaGameId: 2108),
        new ExecutableDungeon(369882464,2128,"丰草层", SpecialEntranceId: 369882464, ExecutionCategory: "mount", RouteLabel: "丰草层", QuotaLimit: 3, QuotaPool: "quota:2128,2129,2130,2131", QuotaGameId: 2128),
        new ExecutableDungeon(370182249,2129,"繁花层", SpecialEntranceId: 370182249, ExecutionCategory: "mount", RouteLabel: "繁花层", QuotaLimit: 3, QuotaPool: "quota:2128,2129,2130,2131", QuotaGameId: 2129),
        new ExecutableDungeon(370421539,2130,"河谷层", SpecialEntranceId: 370421539, ExecutionCategory: "mount", RouteLabel: "河谷层", QuotaLimit: 3, QuotaPool: "quota:2128,2129,2130,2131", QuotaGameId: 2130),
        new ExecutableDungeon(370421540,2131,"云顶层", SpecialEntranceId: 370421540, ExecutionCategory: "mount", RouteLabel: "云顶层", QuotaLimit: 3, QuotaPool: "quota:2128,2129,2130,2131", QuotaGameId: 2131),
        new ExecutableDungeon(369432386,7001,"静行", SpecialEntranceId: 369432386, ExecutionCategory: "pet-training", RouteLabel: "万灵馆 → 静行", ContinuationMaps: [7002]),
        new ExecutableDungeon(369432387,7001,"静武", SpecialEntranceId: 369432387, ExecutionCategory: "pet-training", RouteLabel: "万灵馆 → 静武", ContinuationMaps: [7003]),
        new ExecutableDungeon(369432388,7001,"静磐", SpecialEntranceId: 369432388, ExecutionCategory: "pet-training", RouteLabel: "万灵馆 → 静磐", ContinuationMaps: [7004]),
        new ExecutableDungeon(369432389,7001,"静幻", SpecialEntranceId: 369432389, ExecutionCategory: "pet-training", RouteLabel: "万灵馆 → 静幻", ContinuationMaps: [7005]),
        new ExecutableDungeon(369432395,2112,"桃花林", SpecialEntranceId: 369432395, ExecutionCategory: "pet", RouteLabel: "桃花林", QuotaLimit: 2, QuotaPool: "quota:2112,2113,2114,2115", QuotaGameId: 2112),
        new ExecutableDungeon(369432396,2113,"雷云台", SpecialEntranceId: 369432396, ExecutionCategory: "pet", RouteLabel: "雷云台", QuotaLimit: 2, QuotaPool: "quota:2112,2113,2114,2115", QuotaGameId: 2113),
        new ExecutableDungeon(369432397,2114,"盘根窟", SpecialEntranceId: 369432397, ExecutionCategory: "pet", RouteLabel: "盘根窟", QuotaLimit: 2, QuotaPool: "quota:2112,2113,2114,2115", QuotaGameId: 2114),
        new ExecutableDungeon(369432398,2115,"流萤森", SpecialEntranceId: 369432398, ExecutionCategory: "pet", RouteLabel: "流萤森", QuotaLimit: 2, QuotaPool: "quota:2112,2113,2114,2115", QuotaGameId: 2115),
        new ExecutableDungeon(369432400,2123,"幽野林", SpecialEntranceId: 369432400, ExecutionCategory: "pet", RouteLabel: "幽野林", QuotaLimit: 2, QuotaPool: "quota:2122,2123,2124,2125", QuotaGameId: 2123),
        new ExecutableDungeon(369432401,2122,"炼狱海", SpecialEntranceId: 369432401, ExecutionCategory: "pet", RouteLabel: "炼狱海", QuotaLimit: 2, QuotaPool: "quota:2122,2123,2124,2125", QuotaGameId: 2122),
        new ExecutableDungeon(369434256,2124,"风雪原", SpecialEntranceId: 369434256, ExecutionCategory: "pet", RouteLabel: "风雪原", QuotaLimit: 2, QuotaPool: "quota:2122,2123,2124,2125", QuotaGameId: 2124),
        new ExecutableDungeon(369644793,2125,"碧水潭", SpecialEntranceId: 369644793, ExecutionCategory: "pet", RouteLabel: "碧水潭", QuotaLimit: 2, QuotaPool: "quota:2122,2123,2124,2125", QuotaGameId: 2125),
        new ExecutableDungeon(371180171,2142,"云武台", SpecialEntranceId: 371180171, ExecutionCategory: "pet", RouteLabel: "云武台", QuotaLimit: 2, QuotaPool: "quota:2142,2143,2144,2145", QuotaGameId: 2142),
        new ExecutableDungeon(371210236,2143,"熔心廊", SpecialEntranceId: 371210236, ExecutionCategory: "pet", RouteLabel: "熔心廊", QuotaLimit: 2, QuotaPool: "quota:2142,2143,2144,2145", QuotaGameId: 2143),
        new ExecutableDungeon(371257959,2144,"咒石岭", SpecialEntranceId: 371257959, ExecutionCategory: "pet", RouteLabel: "咒石岭", QuotaLimit: 2, QuotaPool: "quota:2142,2143,2144,2145", QuotaGameId: 2144),
        new ExecutableDungeon(371300326,2145,"罡风崖", SpecialEntranceId: 371300326, ExecutionCategory: "pet", RouteLabel: "罡风崖", QuotaLimit: 2, QuotaPool: "quota:2142,2143,2144,2145", QuotaGameId: 2145),
        new ExecutableDungeon(369413928,2034,"守卫须弥山·城南", SpecialEntranceId: 369413928, ExecutionCategory: "guardian", RouteLabel: "守卫须弥山·城南", QuotaLimit: 1, QuotaPool: "quota:2034", QuotaGameId: 2034),
        new ExecutableDungeon(369413929,2054,"守卫须弥山·城东", SpecialEntranceId: 369413929, ExecutionCategory: "guardian", RouteLabel: "守卫须弥山·城东", QuotaLimit: 1, QuotaPool: "quota:2054", QuotaGameId: 2054),
        new ExecutableDungeon(369413930,2067,"守卫须弥山·城北", SpecialEntranceId: 369413930, ExecutionCategory: "guardian", RouteLabel: "守卫须弥山·城北 → 三才祖巫", ContinuationMaps: [2080], QuotaLimit: 1, QuotaPool: "quota:2067", QuotaGameId: 2067),
        new ExecutableDungeon(369413931,2126,"守卫须弥山·城西", SpecialEntranceId: 369413931, ExecutionCategory: "guardian", RouteLabel: "守卫须弥山·城西"),
        new ExecutableDungeon(371902876,2146,"凤凰祭坛·地枢", SpecialEntranceId: 371902876, ExecutionCategory: "ancient", RouteLabel: "凤凰祭坛·地枢", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2146),
        new ExecutableDungeon(371902881,2160,"凤凰祭坛·天穹", SpecialEntranceId: 371902881, ExecutionCategory: "ancient", RouteLabel: "凤凰祭坛·天穹", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2160),
        new ExecutableDungeon(371902877,2147,"蛟龙祭坛·地枢", SpecialEntranceId: 371902877, ExecutionCategory: "ancient", RouteLabel: "蛟龙祭坛·地枢", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2147),
        new ExecutableDungeon(371962822,2162,"蛟龙祭坛·天穹", SpecialEntranceId: 371962822, ExecutionCategory: "ancient", RouteLabel: "蛟龙祭坛·天穹", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2162),
        new ExecutableDungeon(371902878,2155,"麒麟祭坛·地枢", SpecialEntranceId: 371902878, ExecutionCategory: "ancient", RouteLabel: "麒麟祭坛·地枢", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2155),
        new ExecutableDungeon(371992378,2163,"麒麟祭坛·天穹", SpecialEntranceId: 371992378, ExecutionCategory: "ancient", RouteLabel: "麒麟祭坛·天穹", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2163),
        new ExecutableDungeon(371902879,2158,"白泽祭坛·地枢", SpecialEntranceId: 371902879, ExecutionCategory: "ancient", RouteLabel: "白泽祭坛·地枢", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2158),
        new ExecutableDungeon(371992455,2167,"白泽祭坛·天穹", SpecialEntranceId: 371992455, ExecutionCategory: "ancient", RouteLabel: "白泽祭坛·天穹", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2167),
        new ExecutableDungeon(371902880,2150,"灵龟祭坛·地枢", SpecialEntranceId: 371902880, ExecutionCategory: "ancient", RouteLabel: "灵龟祭坛·地枢", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2150),
        new ExecutableDungeon(372022041,2168,"灵龟祭坛·天穹", SpecialEntranceId: 372022041, ExecutionCategory: "ancient", RouteLabel: "灵龟祭坛·天穹", QuotaLimit: 2, QuotaPool: "quota:2146,2147,2150,2155,2158,2160,2162,2163,2167,2168", QuotaGameId: 2168),
        new ExecutableDungeon(369433331,2024,"赤鲤巢穴", SpecialEntranceId: 369433331, ExecutionCategory: "forest", RouteLabel: "森林水底 → 赤鲤巢穴", ContinuationMaps: [2036]),
        new ExecutableDungeon(369433332,2024,"黄尝巢穴", SpecialEntranceId: 369433332, ExecutionCategory: "forest", RouteLabel: "森林水底 → 黄尝巢穴", ContinuationMaps: [2037]),
        new ExecutableDungeon(369433333,2024,"白鳝巢穴", SpecialEntranceId: 369433333, ExecutionCategory: "forest", RouteLabel: "森林水底 → 白鳝巢穴", ContinuationMaps: [2038]),
        new ExecutableDungeon(369433334,2024,"乌鲳巢穴", SpecialEntranceId: 369433334, ExecutionCategory: "forest", RouteLabel: "森林水底 → 乌鲳巢穴", ContinuationMaps: [2043]),
        new ExecutableDungeon(369434166,2025,"水之石", SpecialEntranceId: 369434166, ExecutionCategory: "forest", RouteLabel: "水底棋室"),
        new ExecutableDungeon(369434169,2049,"火之石", SpecialEntranceId: 369434169, ExecutionCategory: "forest", RouteLabel: "森林火洞") }.Concat(ActivityExecutionCatalog.Defaults).ToArray());
    public static IEnumerable<ExecutableDungeon> AllMaps => Maps.Concat(ActivityExecutionCatalog.All);
    public static ExecutableDungeon? Find(TaskInstance task) => task.Kind == "dungeon" && task.Dungeon is { } selection && ActivityExecutionCatalog.Valid(selection) ? ActivityExecutionCatalog.Find(selection) ?? Maps.FirstOrDefault(m => m.ControlId == selection.StageId) : null;
    public static bool IsSpiral(ExecutableDungeon? map) => map?.PreparationMaps is [2007];
    public static string? Blocker(TaskInstance task)
    {
        if (Find(task) is not { } map) return "此关卡无法在助手中刷取。请选择其他关卡。";
        if (map.ActivityOperation=="zhu-xie" && task.Settings.DoNotClear) return "魔渊诛邪按独立挑战流程完成，请关闭不通关；最多完成前八关。";
        if (task.Settings.AllowActivityItems && map.MapId!=2139) return "只有仙境危机可配置蟠桃篮。";
        if (task.Settings.RepeatMode is not ("fixed" or "manual" or "available")) return "重复方式无效。";
        if (task.Settings.RepeatMode == "available" && map.StaminaCost == 0 && map.QuotaLimit == 0 && map.ActivityOperation=="") return "本组关卡没有可计算的资源次数上限，请选择固定次数或手动停止。";
        if (task.Settings.RepeatCount is < 1 or > 10000) return "固定刷取次数需为 1～10000 次。";
        if (task.Settings.PointBudget < 0) return "点券支出上限不能为负数。";
        if (task.Settings.AllowPointCurrency && !DungeonPointCosts.Supports(map)) return "本功能没有已核对的点券追加次数规则，请关闭点券选项。";
        if (task.Settings.AllowPointCurrency && task.Settings.PointBudget == 0) return "启用点券后，请设置本任务的点券支出上限。";
        if (task.Settings.ReserveStamina < 0 || task.Settings.OnInsufficient is not ("skip" or "stop")) return "体力保留值或资源不足策略无效。";
        if (task.Settings.SettlementDelayMs is < 1 or > 60000 || task.Settings.BetweenRoundsMs is < 0 or > 60000) return "结算间隔需为 1～60000 毫秒，轮间等待需为 0～60000 毫秒。";
        return null;
    }
    public static string? PlanBlocker(RoutinePlan plan)
    {
        var enabled = plan.Tasks.Where(t => t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t)).ToList();
        if (enabled.Count == 0) return "请先勾选要执行的任务。";
        foreach (var task in enabled)
            if (Blocker(task) is { } reason) return $"第 {plan.Tasks.IndexOf(task)+1} 项：{reason}";
        return ExecutionCapacity.Check(enabled);
    }
}

public static class ExecutionCapacity
{
    public const int Limit=10000;
    public const string LimitReason="已达到单次运行 10000 步或轮上限，剩余内容未执行。";
    public static string? Check(IReadOnlyList<TaskInstance> tasks)
    {
        long known=0;
        for(int i=0;i<tasks.Count;i++)
        {
            var task=tasks[i];
            if(task.Kind=="dungeon")
            {
                if(task.Settings.RepeatMode=="manual" && i!=tasks.Count-1)
                    return "手动停止的任务请放在方案末尾，确保前面的任务可以依次完成。";
                known+=task.Settings.RepeatMode=="fixed" ? task.Settings.RepeatCount : 1;
            }
            else if(DailyExecutionCatalog.BattleRounds(task) is int rounds)
                known+=(long)rounds*(task.DefinitionId=="RCP-019" && task.Daily.DisassembleFeathers ? 2 : 1);
            else known+=DailyExecutionCatalog.Find(task)?.Steps.Count??1;
            if(known>Limit) return "单次方案最多执行 10000 步或轮，请减少次数或拆分方案。";
        }
        return null;
    }
}

public interface IDungeonRoundBackend
{
    Task<DungeonRoundPermit> PreflightAsync(ExecutableDungeon map, ExecutionSettings settings, CancellationToken token)
        => Task.FromResult(map.StaminaCost == 0 && map.QuotaLimit == 0 && map.ActivityOperation=="" ? DungeonRoundPermit.Free : new(false,"unknown","体力未读取，已停止刷取。"));
    Task<MaterialTrialReply> BeginAsync(ExecutableDungeon map, Guid runId, CancellationToken token);
    Task<MaterialTrialReply> SettleAsync(ExecutableDungeon map, Guid runId, CancellationToken token);
}
public sealed record DungeonRoundPermit(bool Allowed, string Status, string? Reason = null, ExecutableDungeon? ResolvedMap = null, IReadOnlyList<DungeonPointCharge>? PointCharges = null)
{
    public int PlannedPointCost => PointCharges?.Sum(c=>c.Cost)??0;
    public static readonly DungeonRoundPermit Free = new(true,"ready");
    public static DungeonRoundPermit Check(ExecutableDungeon map, ExecutionSettings settings, GameResourceReadback? resources, DateTimeOffset now)
    {
        if (map.StaminaCost == 0 && map.QuotaLimit == 0 && map.ActivityOperation=="") return Free;
        if (resources is null || now-resources.ObservedAt > TimeSpan.FromMinutes(2) || resources.ObservedAt > now.AddSeconds(5))
            return new(false,"unknown","未能核对当前资源，已停止。");
        if (map.ActivityOperation=="zhu-xie")
        {
            if (!resources.Values.TryGetValue("zhu-xie-current",out var progress) || !progress.Confirmed || progress.Available<0 || now-progress.ObservedAt>TimeSpan.FromMinutes(2) || progress.ObservedAt>now.AddSeconds(5))
                return new(false,"unknown","未能核对魔渊诛邪进度，已停止。");
            return progress.Available>=8 ? new(false,"insufficient","魔渊诛邪前八关已完成；第九关请在游戏中自行挑战。") : Free;
        }
        var charges=new List<DungeonPointCharge>();
        if (map.QuotaLimit>0)
        {
            var requirements=new List<(int Id,int Limit,string Pool,string Period)> { (map.QuotaGameId==0?map.MapId:map.QuotaGameId,map.QuotaLimit,map.QuotaPool!,map.QuotaPeriod) };
            if(map.OwnQuotaLimit>0) requirements.Add((map.MapId,map.OwnQuotaLimit,"quota:"+map.MapId,"daily"));
            foreach(var rule in requirements)
            {
                var quota=resources.Quotas.SingleOrDefault(q=>q.GameId==rule.Id);
                if (quota is null || quota.PoolId!=rule.Pool || quota.Limit!=rule.Limit || quota.Period!=rule.Period || quota.Used<0 || quota.Remaining!=Math.Max(0,quota.Limit-quota.Used))
                    return new(false,"unknown","未能核对本组共用次数，已停止。");
                if(quota.Remaining<=0)
                {
                    var price=DungeonPointCosts.Find(rule.Id,rule.Pool,rule.Limit,rule.Period);
                    if(!settings.AllowPointCurrency || price is null || !(price.MapId==map.MapId || (map.PreparationMaps??[]).Contains(price.MapId)))
                        return new(false,"insufficient",rule.Period=="weekly"?"本组本周次数已用尽，未启用或不支持点券追加。":"本关或公共入口的次数已用尽，未启用或不支持点券追加。");
                    charges.Add(new(price.MapId,price.Cost));
                }
            }
        }
        if(charges.Count>0)
        {
            var cost=charges.Sum(c=>c.Cost);
            if(settings.PointBudget<cost) return new(false,"insufficient",$"点券预算不足：本任务剩余预算 {settings.PointBudget}，本轮需要 {cost}。");
            if(!resources.Values.TryGetValue("points",out var points) || !points.Confirmed || points.Available<0 || now-points.ObservedAt>TimeSpan.FromMinutes(2) || points.ObservedAt>now.AddSeconds(5))
                return new(false,"unknown","点券余额未读取，已停止刷取。");
            if(points.Available<cost) return new(false,"insufficient",$"点券余额不足：当前 {points.Available}，本轮需要 {cost}。");
        }
        var ready=new DungeonRoundPermit(true,"ready",PointCharges:charges);
        if(map.StaminaCost==0) return ready;
        if (!resources.Values.TryGetValue("stamina",out var stamina) || !stamina.Confirmed || stamina.Available < 0 ||
            now-stamina.ObservedAt > TimeSpan.FromMinutes(2) || stamina.ObservedAt > now.AddSeconds(5))
            return new(false,"unknown","体力未读取，已停止刷取。");
        return stamina.Available-(long)settings.ReserveStamina >= map.StaminaCost ? ready :
            new(false,"insufficient",$"体力不足：当前 {stamina.Available}，保留 {settings.ReserveStamina}，本轮需要 {map.StaminaCost}。");
    }
}
public sealed record DungeonTaskProgress(Guid TaskId, string Name, int Planned, int Attempts, int Confirmed, string Status, string RepeatMode = "fixed", int PointBudget = 0, long PointsSpent = 0, int UnknownPointCharges = 0, string Kind = "dungeon", IReadOnlyList<DailyStepRecord>? DailySteps = null, string? EndReason=null);
public sealed record DungeonExecutionRecord(Guid BatchId, string Name, DateTimeOffset StartedAt, DateTimeOffset? EndedAt,
    string Status, string Stage, int TaskIndex, int Round, IReadOnlyList<DungeonTaskProgress> Tasks,
    IReadOnlyList<MaterialDrop> Drops, int UnknownDropRounds, string? Reason = null, int ExecutionFlowVersion = 0, QuickOrigin? QuickSource=null,string? QuestScope=null)
{
    public int Attempts => Tasks.Sum(t => t.Attempts);
    public int Confirmed => Tasks.Sum(t => t.Confirmed);
    public long PointsSpent => Tasks.Sum(t=>t.PointsSpent);
    public int UnknownPointCharges => Tasks.Sum(t=>t.UnknownPointCharges);
}
public sealed class DungeonExecutionJournal(string directory)
{
    private readonly string path = Path.Combine(directory,"execution-runs.json");
    public IReadOnlyList<DungeonExecutionRecord> Read()
    {
        if (!File.Exists(path)) return [];
        if (new FileInfo(path).Length > 32*1024*1024) throw new InvalidDataException("执行记录过大。");
        var rows = JsonSerializer.Deserialize<List<DungeonExecutionRecord>>(File.ReadAllText(path),JsonFormat.Options) ?? throw new InvalidDataException("执行记录无效。");
        if (rows.Count > 100 || rows.Any(r => r is null || r.BatchId == Guid.Empty || r.Tasks is null || r.Drops is null || r.Tasks.Count is < 1 or > 500 || r.Drops.Count > 512 ||
            r.Status is not ("running" or "completed" or "partial" or "stopped" or "rejected" or "uncertain") || r.UnknownDropRounds is < 0 or > 20000 ||
            r.Tasks.Any(t => t is null || !DailyHistory.Valid(t) || t.Attempts is < 0 or > 10000 || t.Planned is < 0 or > 10000 || t.Confirmed < 0 || t.Confirmed > t.Attempts || t.PointBudget<0 || t.PointsSpent<0 || t.PointsSpent>9007199254740991L || t.UnknownPointCharges<0 || t.UnknownPointCharges>t.Attempts) ||
            r.Drops.Any(d => d is null || d.ItemId==0 || string.IsNullOrWhiteSpace(d.Name) || d.Name.Length>96 || d.Name.Any(char.IsControl) || d.Quantity<=0))) throw new InvalidDataException("执行记录无效。");
        return rows.Select(r => r.EndedAt is not null && r.ExecutionFlowVersion==0 && r.Tasks.Any(t=>t.Attempts>0 && DungeonExecutionCatalog.HadMissingBossPhase(t.Name)) ? r with {
            ExecutionFlowVersion=1, Status="partial", Stage="旧版流程不完整",
            Tasks=r.Tasks.Select(t=>t.Attempts>0 && DungeonExecutionCatalog.HadMissingBossPhase(t.Name)?t with { Confirmed=0,Status="incomplete" }:t).ToArray(),
            Reason="旧记录只包含噩梦副本首关的结算，整轮奖励缺少明细。"
        } : r).Select(r=>r with { Tasks=r.Tasks.Select(DailyHistory.Interrupted).ToArray() }).Select(r => r.EndedAt is null ? r with { Status="uncertain", Stage="上次运行中断", Reason="结果未确认。" } : r).ToList();
    }
    public void Write(DungeonExecutionRecord record)
    {
        if(record.Tasks.Any(t=>!DailyHistory.Valid(t)))throw new InvalidDataException("日常步骤记录无效。");
        Directory.CreateDirectory(directory);
        var rows = Read().Where(r => r.BatchId != record.BatchId).Prepend(record).Take(100).ToList();
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(rows,JsonFormat.Options));
        File.Move(path+".tmp",path,true);
    }
}

// One serialized runner owns an immutable snapshot. Stopping cancels only the
// between-round wait; an entered round is settled once before stopping.
public sealed class DungeonPlanRunner(IDungeonRoundBackend backend,
    Action<MaterialRunRecord> storeRound, Action<DungeonExecutionRecord> storeExecution,
    Func<int,CancellationToken,Task>? delay = null, IDailyStepBackend? dailyBackend = null)
{
    private readonly CancellationTokenSource stopWait = new();
    private int stop, started;
    public bool StopRequested => Volatile.Read(ref stop) != 0;
    public void RequestStop() { Interlocked.Exchange(ref stop,1); stopWait.Cancel(); }
    public event Action<DungeonExecutionRecord>? Changed;
    public async Task<DungeonExecutionRecord> RunAsync(RoutinePlan source)
    {
        if (Interlocked.Exchange(ref started,1) != 0) throw new InvalidOperationException("方案已启动。");
        var plan = JsonSerializer.Deserialize<RoutinePlan>(JsonSerializer.Serialize(source,JsonFormat.Options),JsonFormat.Options)!;
        if ((dailyBackend is null?DungeonExecutionCatalog.PlanBlocker(plan):DailyExecutionCatalog.PlanBlocker(plan)) is { } blocker) throw new InvalidOperationException(blocker);
        var tasks = plan.Tasks.Where(t => t.Enabled && !DailyExecutionCatalog.IsLocalSurvival(t)).ToList();
        var state = new DungeonExecutionRecord(Guid.NewGuid(),plan.Name,DateTimeOffset.UtcNow,null,"running","准备执行",0,0,
            tasks.Select(t => DailyExecutionCatalog.Find(t) is { } flow ? new DungeonTaskProgress(t.InstanceId,flow.Name,flow.Steps.Count,0,0,"waiting",PointBudget:t.Settings.AllowPointCurrency?t.Settings.PointBudget:0,Kind:"daily",DailySteps:[]) : new DungeonTaskProgress(t.InstanceId,DungeonExecutionCatalog.Find(t)!.Name,t.Settings.RepeatMode=="fixed" ? t.Settings.RepeatCount : 0,0,0,"waiting",t.Settings.RepeatMode,t.Settings.AllowPointCurrency?t.Settings.PointBudget:0)).ToArray(),[],0,ExecutionFlowVersion:2);
        var totals = new Dictionary<uint,MaterialDrop>();
        void Publish()
        {
            storeExecution(state); // Must succeed before another game mutation.
            Changed?.Invoke(state);
        }
        void UpdateTask(int index, Func<DungeonTaskProgress,DungeonTaskProgress> update)
        { var rows=state.Tasks.ToArray(); rows[index]=update(rows[index]); state=state with { Tasks=rows }; }
        Task Wait(int ms, CancellationToken token) => delay is null ? Task.Delay(ms,token) : delay(ms,token);
        MaterialRunRecord? current = null;
        bool feeReserved=false,beginSent=false;
        bool incomplete = false;
        var unresolved=new HashSet<string>();
        static string ActionKey(TaskInstance task)=>DailyExecutionCatalog.Definition(task)?.Operation ??
            DailyExecutionCatalog.Find(task)?.Key ?? task.DefinitionId;
        void StopAtLimit()
        {
            state=state with {Reason=ExecutionCapacity.LimitReason};
            RequestStop();
        }
        try
        {
            Publish();
            for (int index=0;index<tasks.Count;index++)
            {
                if(StopRequested)break;
                if(state.Attempts>=ExecutionCapacity.Limit) { StopAtLimit();break; }
                state=state with {Reason=null};
                if(DailyExecutionCatalog.Find(tasks[index]) is { } flow)
                {
                    var operation=ActionKey(tasks[index]);
                    if(unresolved.Contains(operation))
                    {
                        UpdateTask(index,t=>t with {Status="not-eligible",EndReason="本批同一操作先前结果未确认，已跳过，未重复提交。"});
                        state=state with {TaskIndex=index,Round=0,Stage="跳过重复操作"};Publish();continue;
                    }
                    var invocation=Guid.NewGuid();
                    state=state with { TaskIndex=index,Round=0,Stage="正在读取日常条件 · "+flow.Name };Publish();
                    using(var preparationTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(120)))
                        flow=await dailyBackend!.PrepareAsync(tasks[index],invocation,preparationTimeout.Token);
                    if(flow.Steps.Count is <1 or >10000)throw new InvalidDataException("日常步骤数量无效。");
                    UpdateTask(index,t=>t with { Name=flow.Name,Planned=flow.Steps.Count });Publish();
                    for(int step=0;step<flow.Steps.Count;step++)
                    {
                        if(StopRequested)break;
                        if(state.Attempts>=ExecutionCapacity.Limit){StopAtLimit();break;}
                        var spec=flow.Steps[step];var id=Guid.NewGuid();
                        bool reserveFee=tasks[index].Settings.AllowPointCurrency;
                        var pending=new DailyStepRecord(id,spec.Name,"pending",null,null,PointsSpent:reserveFee?null:0,PointStatus:reserveFee?"pending":"free");
                        UpdateTask(index,t=>t with { Attempts=t.Attempts+1,UnknownPointCharges=t.UnknownPointCharges+(reserveFee?1:0),Status="running",DailySteps=(t.DailySteps??[]).Append(pending).ToArray() });
                        state=state with { Round=step+1,Stage=$"{flow.Name} · {step+1}/{flow.Steps.Count} · {spec.Name}" };
                        Publish(); // Persist this pending mutation before the backend call.
                        if(StopRequested)
                        {
                            UpdateTask(index,t=>t with { Attempts=t.Attempts-1,UnknownPointCharges=t.UnknownPointCharges-(reserveFee?1:0),DailySteps=t.DailySteps!.Where(r=>r.RunId!=id).ToArray() });
                            break;
                        }
                        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                        var reply=await dailyBackend!.ExecuteAsync(flow,step,invocation,id,timeout.Token);
                        if(reply.RunId!=id || reply.Workflow!=flow.Key || reply.Step!=step || reply.Status is not ("confirmed" or "rejected" or "uncertain") || !DailyHistory.Valid(new(id,flow.Name,1,1,reply.Status=="confirmed"?1:0,"running",Kind:"daily",DailySteps:[new(id,spec.Name,reply.Status,reply.Code,reply.Rewards,reply.Outcome,reply.PointsSpent,reply.PointStatus,reply.UnknownRewardParts,reply.Costs,reply.Detail,reply.Gains,reply.QuestReceipt)])))throw new InvalidDataException("日常回复未能核对。");
                        UpdateTask(index,t=>t with { Confirmed=t.Confirmed+(reply.Status=="confirmed"?1:0),PointsSpent=checked(t.PointsSpent+(reply.PointsSpent??0)),UnknownPointCharges=t.UnknownPointCharges-(reserveFee?1:0)+(reply.PointStatus is "unknown" or "pending"?1:0),DailySteps=t.DailySteps!.Select(r=>r.RunId==id?r with { Status=reply.Status,Code=reply.Code,Rewards=reply.Rewards,Outcome=reply.Outcome,PointsSpent=reply.PointsSpent,PointStatus=reply.PointStatus,UnknownRewardParts=reply.UnknownRewardParts,Costs=reply.Costs,Detail=reply.Detail,Gains=reply.Gains,QuestReceipt=reply.QuestReceipt }:r).ToArray() });
                        if(reply.Status=="confirmed" || reply.Outcome=="Partial")
                        {
                            foreach(var d in reply.Rewards??[])totals[d.ItemId]=d with { Quantity=checked(d.Quantity+(totals.TryGetValue(d.ItemId,out var old)?old.Quantity:0)) };
                            state=state with { Drops=totals.Values.ToArray(),UnknownDropRounds=state.UnknownDropRounds+(reply.Rewards is null && reply.UnknownRewardParts==0?1:0)+reply.UnknownRewardParts };
                        }
                        if(reply.Status=="uncertain")
                        {
                            incomplete=true;
                            bool paid=reserveFee || reply.PointStatus!="free" || reply.PointsSpent!=0;
                            bool independent=operation is not ("arena" or "pet-arena" or "dungeon-recipe" or "three-stars" or
                                "sailing" or "spiral-five" or "theme" or "forum" or "wanted" or "wanted-shenyu" or "quest-wanted" or "quest-shenyu");
                            string why=reply.Detail??"未取得可核实的回执，请先核对游戏记录。";
                            UpdateTask(index,t=>t with {Status="uncertain",EndReason=why});
                            bool canContinue=!paid && independent && !StopRequested && index+1<tasks.Count;
                            if(canContinue)
                            {
                                state=state with {Stage="核对同一存档，未重试当前任务"};Publish();
                                using var refreshTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
                                if(!StopRequested && await dailyBackend.RefreshSameSaveAsync(refreshTimeout.Token) && !StopRequested)
                                {
                                    unresolved.Add(operation);
                                    UpdateTask(index,t=>t with {EndReason=why+" 已重新核对存档，跳过本项余下步骤。"});
                                    Publish();break;
                                }
                            }
                            var reason=paid?"涉及点券，请核对支出。":!independent?"需先核对关卡或任务状态。":
                                canContinue?"未能重新确认同一存档。":"请在游戏内核对。";
                            state=state with {Status="uncertain",Reason=$"{flow.Name}第 {step+1} 步未确认，已停止。{reason}"};goto End;
                        }
                        if(reply.Status=="rejected" && reply.Outcome is not ("AlreadyCompleted" or "NoAvailableAttempts"))incomplete=true;
                        if(reply.PointStatus is "unknown" or "mismatch")
                        { UpdateTask(index,t=>t with { Status="uncertain" });state=state with { Status="uncertain",Reason="点券支出未确认，已停止后续任务。" };goto End; }
                        // Each star has its own free attempt. Exhausting one does not exhaust the others.
                        bool independentStars=tasks[index].DefinitionId=="RCP-001" ||
                            DailyExecutionCatalog.Definition(tasks[index])?.Operation=="three-stars";
                        if(reply.Status=="rejected" && (reply.Outcome is "PetTeamRequired" or "PetTeamInvalid" or "Partial" or "StateUnverified" or "SelectionUnavailable" or "NotOpen" ||
                            reply.Outcome=="NoAvailableAttempts" && !independentStars))
                        { Publish();break; }
                        if(reply.Status=="rejected" && reply.Outcome is "InsufficientResources" or "PermissionRequired")
                        {
                            Publish();
                            if(tasks[index].Settings.OnInsufficient=="stop")
                            { UpdateTask(index,t=>t with { Status="insufficient" });state=state with { Status="partial",Reason="日常资源或消耗权限不足，已按设置停止方案。" };goto End; }
                            break;
                        }
                        Publish();
                        int wait=Math.Max(spec.DelayAfterMs,DailyExecutionCatalog.IsPrepared(tasks[index])?tasks[index].Settings.BetweenRoundsMs:0);
                        if(wait>0 && !StopRequested && state.Attempts<ExecutionCapacity.Limit && (step+1<flow.Steps.Count || index+1<tasks.Count))
                        {try{await Wait(wait,stopWait.Token);}catch(OperationCanceledException)when(StopRequested){break;}}
                    }
                    if(state.Tasks[index].Status=="uncertain")continue;
                    UpdateTask(index,t=>t with { Status=StopRequested?"stopped":t.DailySteps!.All(s=>s.Status=="confirmed" || s.Outcome is "AlreadyCompleted" or "NoAvailableAttempts")?"completed":t.Confirmed>0?"partial":"not-eligible" });
                    Publish();if(StopRequested)break;continue;
                }
                var task = tasks[index];
                var target = DungeonExecutionCatalog.Find(task)!;
                var map = target with
                {
                    DoNotClear = !DungeonExecutionCatalog.IsSpiral(target) && task.Settings.DoNotClear,
                    ReserveStamina = task.Settings.ReserveStamina,
                    AllowActivityItems = task.Settings.AllowActivityItems
                };
                int remaining=ExecutionCapacity.Limit-state.Attempts;
                int count=task.Settings.RepeatMode!="fixed" ? remaining : Math.Min(task.Settings.RepeatCount,remaining);
                bool truncated=task.Settings.RepeatMode!="fixed" || count<task.Settings.RepeatCount;
                for (int round=1;round<=count;round++)
                {
                    if (StopRequested) break;
                    using var preflightTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    state=state with { TaskIndex=index,Round=round,Stage=map.StaminaCost>0 || map.QuotaLimit>0?"正在核对资源 · "+map.Name:"准备进入 · "+map.Name };Publish();
                    var roundSettings=task.Settings.Copy();
                    roundSettings.PointBudget=(int)Math.Max(0,task.Settings.PointBudget-state.Tasks[index].PointsSpent);
                    var permit=await backend.PreflightAsync(map,roundSettings,preflightTimeout.Token);
                    if (StopRequested) break;
                    if (!permit.Allowed)
                    {
                        if (permit.Status!="insufficient")
                        { UpdateTask(index,t=>t with { Status="uncertain" });state=state with { Status="uncertain",Reason=permit.Reason };goto End; }
                        bool expected=task.Settings.RepeatMode=="available";
                        incomplete |= !expected;
                        UpdateTask(index,t=>t with { Status=expected?"exhausted":"insufficient",EndReason=permit.Reason });
                        state=state with { Reason=permit.Reason };Publish();
                        if (task.Settings.OnInsufficient=="stop") { state=state with { Status=expected && !incomplete && index==tasks.Count-1?"completed":expected && !incomplete?"stopped":"partial" };goto End; }
                        break;
                    }
                    var roundMap=(permit.ResolvedMap??map) with { AllowPointCurrency=task.Settings.AllowPointCurrency,PointBudgetRemaining=roundSettings.PointBudget };
                    if (permit.ResolvedMap is not null && !ActivityExecutionCatalog.AcceptResolved(map,roundMap)) throw new InvalidDataException("活动场景核对失败。");
                    if(!DungeonPointCosts.ValidQuote(roundMap,roundSettings,permit.PointCharges)) throw new InvalidDataException("点券费用核对失败。");
                    UpdateTask(index,t=>t with { Attempts=t.Attempts+1,Status="running" });
                    var phases=(roundMap.PreparationMaps??[]).Concat(new[]{roundMap.MapId}).Concat(roundMap.ContinuationMaps??[]).ToArray();
                    var phaseNames=map.RouteLabel?.Split(" → ");
                    for (int phase=0;phase<phases.Length;phase++)
                    {
                        var phaseMap=roundMap with { MapId=phases[phase],ExpectedPointCost=permit.PointCharges?.SingleOrDefault(c=>c.MapId==phases[phase])?.Cost??0,PointBudgetRemaining=(int)Math.Max(0,task.Settings.PointBudget-state.Tasks[index].PointsSpent),StaminaCost=phase==0?map.StaminaCost:0,ContinuationMaps=null,
                            Name=phases.Length==1?map.Name:$"{map.Name} · 阶段 {phase+1}/{phases.Length}"+(phaseNames?.Length==phases.Length?" · "+phaseNames[phase]:map.StaminaCost>0 && phases[phase]>=10000?" · BOSS 关":"") };
                        state=state with { TaskIndex=index,Round=round,Stage="正在进入 · "+map.Name };
                        current=new(Guid.NewGuid(),DateTimeOffset.UtcNow,null,"running","entering",true,false,null,null,null,phaseMap.Name,state.BatchId,round,phaseMap.DoNotClear,task.InstanceId,2,phaseMap.ExpectedPointCost,phaseMap.ExpectedPointCost>0?null:0,phaseMap.ExpectedPointCost>0?"pending":"free");
                        beginSent=false;feeReserved=false;
                        storeRound(current);
                        if(phaseMap.ExpectedPointCost>0) { UpdateTask(index,t=>t with { UnknownPointCharges=t.UnknownPointCharges+1 });feeReserved=true; }
                        state=state with { Stage="正在进入 · "+phaseMap.Name };Publish();
                        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(120));
                        beginSent=true;
                        var entered=await backend.BeginAsync(phaseMap,current.RunId,timeout.Token);
                        if (entered.RunId != current.RunId) throw new InvalidDataException("运行标识不匹配。");
                        current=current with { PointsSpent=entered.PointsSpent,PointStatus=entered.PointStatus };
                        UpdateTask(index,t=>t with { PointsSpent=checked(t.PointsSpent+(entered.PointsSpent??0)),UnknownPointCharges=t.UnknownPointCharges-(feeReserved?1:0)+(entered.PointStatus=="unknown"?1:0) });
                        feeReserved=false;
                        storeRound(current);
                        bool pointIssue=entered.PointStatus is "unknown" or "mismatch";
                        if (entered.Status != "entered")
                        {
                            var reason = entered.Error == "BagSpaceInsufficient"
                                ? "背包空间不足，已停止方案。请腾出格子后再试。"
                                : "游戏未确认进入副本，已停止方案。";
                            current=current with { EndedAt=DateTimeOffset.UtcNow,Status=entered.Status=="rejected" ? "rejected":"uncertain",Stage="ended",Reason=reason };
                            storeRound(current);UpdateTask(index,t => t with { Status=current.Status });
                            state=state with { Status=current.Status,Reason=current.Reason };current=null;goto End;
                        }
                        state=state with { Stage=(pointIssue?"点券需核对 · 等待当前轮结算 · ":"等待结算 · ")+phaseMap.Name };Publish();
                        await Wait(Math.Max(task.Settings.SettlementDelayMs,phaseMap.MinimumDelayMs),timeout.Token);
                        state=state with { Stage="正在结算 · "+phaseMap.Name };Publish();
                        var result=await backend.SettleAsync(phaseMap,current.RunId,timeout.Token);
                        if (result.RunId != current.RunId) throw new InvalidDataException("结算标识不匹配。");
                        if(result.PointsSpent!=entered.PointsSpent || result.PointStatus!=entered.PointStatus) throw new InvalidDataException("两次读取的点券扣费不同。");
                        bool confirmed=result.Status=="confirmed";
                        current=current with { EndedAt=DateTimeOffset.UtcNow,Stage="ended",Status=confirmed?"completed":"uncertain",Confirmed=confirmed,
                            Reason=confirmed?null:"副本结算未确认，已停止方案。",RewardRows=result.RewardRows,Drops=confirmed?result.Drops:null,
                            PartialDropDetails=confirmed && result.PartialDropDetails };
                        storeRound(current);
                        if (!confirmed)
                        { UpdateTask(index,t => t with { Status="uncertain" });state=state with { Status="uncertain",Reason=current.Reason };current=null;goto End; }
                        foreach (var drop in current.Drops ?? [])
                            totals[drop.ItemId]=drop with { Quantity=checked(drop.Quantity+(totals.TryGetValue(drop.ItemId,out var old)?old.Quantity:0)) };
                        bool unreadDrops=current.Drops is null || current.PartialDropDetails;
                        state=state with { Drops=totals.Values.ToArray(),UnknownDropRounds=state.UnknownDropRounds+(unreadDrops?1:0),Stage="结算已确认 · "+map.Name };
                        if (phase==phases.Length-1) UpdateTask(index,t => t with { Confirmed=t.Confirmed+1,Status=round==count && !truncated?"completed":"running" });
                        if(pointIssue)
                        {
                            UpdateTask(index,t=>t with { Status="uncertain" });
                            state=state with { Status="uncertain",Reason="副本已结算。点券扣费未确认或与预估不符，已停止方案。" };
                            Publish();current=null;goto End;
                        }
                        Publish();current=null;
                    }
                    if (StopRequested) break;
                    if (state.Attempts<ExecutionCapacity.Limit && (round<count || index<tasks.Count-1))
                    {
                        state=state with { Stage="轮间等待" };Publish();
                        try { await Wait(task.Settings.BetweenRoundsMs,stopWait.Token); }
                        catch (OperationCanceledException) when (StopRequested) { break; }
                    }
                }
                if (StopRequested) break;
                if (state.Attempts>=ExecutionCapacity.Limit && (index<tasks.Count-1 || truncated)) StopAtLimit();
            }
            state=state with { Status=StopRequested?"stopped":incomplete?"partial":"completed" };
            if(unresolved.Count>0 && !StopRequested && state.Reason==null)
                state=state with {Reason="部分任务回执未确认，已跳过对应余下步骤，请勿直接重跑整套方案。"};
            if (StopRequested && state.Reason!=ExecutionCapacity.LimitReason)
                state=state with {Reason="已按请求停止，未继续后续操作。"};
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or JsonException or OperationCanceledException or TimeoutException or GameAccountSessionExpiredException)
        {
            state=state with { Tasks=state.Tasks.Select(DailyHistory.Interrupted).ToArray() };
            if (current is { EndedAt: null })
            {
                if(current.PointStatus=="pending")
                {
                    current=current with { PointStatus=beginSent?"unknown":"free",PointsSpent=beginSent?null:0 };
                    UpdateTask(state.TaskIndex,t=>t with { UnknownPointCharges=t.UnknownPointCharges-(feeReserved?1:0)+(beginSent?1:0) });
                    feeReserved=false;
                }
                current=current with { EndedAt=DateTimeOffset.UtcNow,Status="uncertain",Stage="ended",Reason="本轮结果未确认。" };
                storeRound(current);
            }
            state=state with { Status="uncertain",Reason="连接或保存记录时出错，已停止方案。" };
        }
        End:
        state=state with { Tasks=state.Tasks.Select(t => t.Status=="running"?t with { Status=StopRequested?"stopped":state.Status }:t).ToArray() };
        if(state.Status is "stopped" or "uncertain" or "rejected" && state.Reason!=null &&
            state.Tasks[state.TaskIndex].Status is "stopped" or "uncertain" or "rejected")
            UpdateTask(state.TaskIndex,t=>t with {EndReason=t.EndReason??state.Reason});
        state=state with { EndedAt=DateTimeOffset.UtcNow,Stage=state.Status switch { "completed"=>"方案已完成","partial"=>"方案部分完成","stopped"=>"已停止",_=>"执行已停止，需要核对" } };
        Publish();return state;
    }
}
