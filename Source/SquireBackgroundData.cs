using System;
using System.Collections.Generic;

namespace MeritMod.Core
{
    /// <summary>
    /// 侍从背景短句的五种人格倾向（与原生 DefaultTraits 一一对应）
    /// </summary>
    public enum BgTrait
    {
        Mercy = 0,
        Valor = 1,
        Honor = 2,
        Generosity = 3,
        Calculating = 4
    }

    /// <summary>
    /// 一条背景短句：第三人称、独立成句、带一个倾向与权重
    /// Delta 允许为负（用于将来补充"负面经历"条目），当前数据全为 +1
    /// </summary>
    public sealed class SquireBgOption
    {
        public readonly string Id;
        public readonly string Text;
        public readonly BgTrait Trait;
        public readonly int Delta;

        public SquireBgOption(string id, string text, BgTrait trait, int delta = 1)
        {
            Id = id;
            Text = text;
            Trait = trait;
            Delta = delta;
        }
    }

    /// <summary>
    /// 侍从背景短句库（方案 B：自建第三人称短句库）
    /// 家庭段按侍从文化抽取，其余阶段全国通用；晋升时各抽一条，累加倾向生成性格。
    /// 数据源：内部资料\侍从背景短句库_草稿.md
    /// </summary>
    public static class SquireBackgroundData
    {
        // ---------- 一、家庭（6 文化 × 6 出身） ----------

        private static readonly List<SquireBgOption> _familyEmpire = new List<SquireBgOption>
        {
            new SquireBgOption("family_empire_landlord", "生于帝国乡间，父亲是本地地主的亲信家臣，随领主骑兵出征，做了半辈子重甲枪骑。", BgTrait.Honor),
            new SquireBgOption("family_empire_merchant", "出身帝国大城的商贾之家，父辈组织商队往来于各城镇，也在市议会里说得上话。", BgTrait.Calculating),
            new SquireBgOption("family_empire_farmer", "家中是帝国乡下的自耕农，田亩不多，够糊口也能余些小钱，是乡里征兵的骨干。", BgTrait.Generosity),
            new SquireBgOption("family_empire_artisan", "家里在城里开着作坊，把乡下来的原料做成货物；父亲在市民团里兼着差事。", BgTrait.Calculating),
            new SquireBgOption("family_empire_hunter", "家住在村庄却没有自己的地，父亲靠打短工和进林子打猎捕兽贴补，总得提防领主的护林人。", BgTrait.Valor),
            new SquireBgOption("family_empire_vagabond", "一家是挤在帝国城墙外商棚区里的贫民，靠各种零活糊口，有时也给城里的帮派跑腿。", BgTrait.Calculating),
            new SquireBgOption("family_empire_scholar", "父亲在城里替官府抄写文书、经手税册，一辈子没摸过刀。", BgTrait.Calculating),
            new SquireBgOption("family_empire_legionary", "父亲是从帝国军团退下来的老兵，腿肚子上留着标枪的疤。", BgTrait.Valor),
            new SquireBgOption("family_empire_acolyte", "家中有人侍奉帝国诸神，逢年过节操持村里的祭仪。", BgTrait.Honor),
            new SquireBgOption("family_empire_fisher", "住在河口的渔村，靠一条小船和一张网养活一家老小。", BgTrait.Generosity),
        };

        private static readonly List<SquireBgOption> _familyVlandia = new List<SquireBgOption>
        {
            new SquireBgOption("family_vlandia_landlord", "生于瓦兰迪亚骑士的侍从之家，父亲替男爵执矛持盾，一生都在马背上讨生活。", BgTrait.Honor),
            new SquireBgOption("family_vlandia_merchant", "家里在瓦兰迪亚的港口城镇做羊毛和布匹买卖，账目比刀剑更让他们上心。", BgTrait.Calculating),
            new SquireBgOption("family_vlandia_farmer", "家中世代耕种瓦兰迪亚的封地，收成先交给领主，留下的才是自己的。", BgTrait.Generosity),
            new SquireBgOption("family_vlandia_artisan", "父亲是瓦兰迪亚镇上的铁匠，替骑士修甲打钉，也替农夫修犁。", BgTrait.Honor),
            new SquireBgOption("family_vlandia_hunter", "一家住在林地边上，父亲替领主打猎护林，也在禁地里偷猎野味补贴家用。", BgTrait.Calculating),
            new SquireBgOption("family_vlandia_vagabond", "家小挤在城墙根的木棚里，父亲当脚夫、母亲做洗衣妇，日子过得紧巴。", BgTrait.Mercy),
            new SquireBgOption("family_vlandia_knight", "父亲是男爵麾下的骑士，家里分着一小块骑士领，养着两匹战马。", BgTrait.Honor),
            new SquireBgOption("family_vlandia_serf", "一家是绑在领主土地上的农奴，收成按份交给庄园，剩下的才归自己。", BgTrait.Generosity),
            new SquireBgOption("family_vlandia_manatarms", "父亲在领主城堡里当差，替骑士驮甲喂马，也算半个军人。", BgTrait.Honor),
            new SquireBgOption("family_vlandia_bowman", "父亲是替领主守林的长弓手，一手好箭术原原本本传给了孩子。", BgTrait.Valor),
        };

        private static readonly List<SquireBgOption> _familySturgia = new List<SquireBgOption>
        {
            new SquireBgOption("family_sturgia_landlord", "父亲是斯特吉亚波雅尔的亲兵，长年在北方的雪原与林地里行军打仗。", BgTrait.Valor),
            new SquireBgOption("family_sturgia_merchant", "家里做的是毛皮与蜂蜜的买卖，货沿着大河一路运到南方的城市。", BgTrait.Calculating),
            new SquireBgOption("family_sturgia_farmer", "家中在斯特吉亚的冻土上开垦薄田，靠种黑麦和打柴熬过漫长冬天。", BgTrait.Generosity),
            new SquireBgOption("family_sturgia_artisan", "父亲是斯特吉亚村里的木匠，造房子、修船、也给领主打造盾牌。", BgTrait.Honor),
            new SquireBgOption("family_sturgia_hunter", "一家住在斯特吉亚的密林深处，父亲以打猎捕貂为生，熟悉每一条兽径。", BgTrait.Valor),
            new SquireBgOption("family_sturgia_vagabond", "家人在斯特吉亚的城镇边缘讨生活，靠伐木、搬货和捡拾柴薪勉强过冬。", BgTrait.Mercy),
            new SquireBgOption("family_sturgia_boatman", "家里的男人都在大河上撑船运货，河面封冻的时节就改走冰道。", BgTrait.Calculating),
            new SquireBgOption("family_sturgia_boyar", "父亲是波雅尔家的旁支，名头好听，分到手的只有一处荒村。", BgTrait.Honor),
            new SquireBgOption("family_sturgia_charcoaler", "一家在林场里伐木烧炭，烧出来的炭供着城里的铁匠铺。", BgTrait.Generosity),
            new SquireBgOption("family_sturgia_shieldmaiden", "母亲是能持盾上阵的女人，孩子打小就看着她磨斧头、补盾牌。", BgTrait.Valor),
        };

        private static readonly List<SquireBgOption> _familyAserai = new List<SquireBgOption>
        {
            new SquireBgOption("family_aserai_landlord", "生于阿塞莱部落贵族的家臣之家，父亲替酋长牵马执刀，守护着绿洲与水源。", BgTrait.Honor),
            new SquireBgOption("family_aserai_merchant", "家里世代走阿塞莱的商道，骆驼队穿越沙海，把香料和盐运到四方。", BgTrait.Calculating),
            new SquireBgOption("family_aserai_farmer", "家中在阿塞莱的绿洲边种椰枣与麦子，靠一条水渠养活全家。", BgTrait.Generosity),
            new SquireBgOption("family_aserai_artisan", "父亲是阿塞莱城镇里的织工，一手地毯与帐篷的手艺远近闻名。", BgTrait.Calculating),
            new SquireBgOption("family_aserai_hunter", "一家在阿塞莱的荒漠边缘放牧，父亲也替商队做向导，认路认水源的本事极好。", BgTrait.Valor),
            new SquireBgOption("family_aserai_vagabond", "家人挤在阿塞莱城镇的外围，靠着给驼队装卸和市集上的零碎活计度日。", BgTrait.Calculating),
            new SquireBgOption("family_aserai_caravanguard", "父亲常年替商队押货走沙路，认得每一口水井和每一处避风的地方。", BgTrait.Valor),
            new SquireBgOption("family_aserai_shepherd", "一家在荒漠边缘放牧，靠几口井和一片薄草场过活。", BgTrait.Generosity),
            new SquireBgOption("family_aserai_scribe", "家里供着一位读过书的老人，会写会算，族里有事都来找他断。", BgTrait.Calculating),
            new SquireBgOption("family_aserai_waterkeeper", "父亲替部落看管水源，分水的公道与否全在他一句话上。", BgTrait.Honor),
        };

        private static readonly List<SquireBgOption> _familyKhuzait = new List<SquireBgOption>
        {
            new SquireBgOption("family_khuzait_landlord", "生于库塞特草原上贵族的牧户，父亲是可汗麾下的骑手，一生都在马背上。", BgTrait.Valor),
            new SquireBgOption("family_khuzait_merchant", "家里赶着马群与羊群往来于草原与城镇之间，做着牲口与皮货的买卖。", BgTrait.Calculating),
            new SquireBgOption("family_khuzait_farmer", "家中在库塞特的草原边上种些粟麦，更多还是靠放牧过活。", BgTrait.Generosity),
            new SquireBgOption("family_khuzait_artisan", "父亲是库塞特聚落里的皮匠与弓匠，替骑手们做马鞍、修弓弦。", BgTrait.Honor),
            new SquireBgOption("family_khuzait_hunter", "一家随水草迁徙，父亲年年带人猎狼护群，孩子的第一课就是骑马和放箭。", BgTrait.Valor),
            new SquireBgOption("family_khuzait_vagabond", "家人在库塞特的迁徙路上落了单，靠替人放牧、拾粪烧火换取口粮。", BgTrait.Mercy),
            new SquireBgOption("family_khuzait_horseman", "一家以马为业，孩子学会走路之前就先学会了骑马。", BgTrait.Valor),
            new SquireBgOption("family_khuzait_shaman", "家里的老人会跳神治病，草原上的人有事都来找他。", BgTrait.Mercy),
            new SquireBgOption("family_khuzait_tanner", "父亲在聚落边上鞣皮，味道不好闻，但换得来盐和茶。", BgTrait.Calculating),
            new SquireBgOption("family_khuzait_herder", "一家随季节转场，羊群就是全部家当，走到哪儿家就在哪儿。", BgTrait.Generosity),
        };

        private static readonly List<SquireBgOption> _familyBattania = new List<SquireBgOption>
        {
            new SquireBgOption("family_battania_landlord", "生于巴旦尼亚山地部落的武士之家，父亲是酋长的护卫，惯用双手长兵器。", BgTrait.Honor),
            new SquireBgOption("family_battania_merchant", "家里在巴旦尼亚的山谷集市上做买卖，把山货与皮革换成盐与铁器。", BgTrait.Calculating),
            new SquireBgOption("family_battania_farmer", "家中在巴旦尼亚的山坡上开出几块薄田，种燕麦养山羊，还得防着邻族来抢。", BgTrait.Generosity),
            new SquireBgOption("family_battania_artisan", "父亲是巴旦尼亚村落里的工匠，会做木器、也会打造箭镞与矛头。", BgTrait.Honor),
            new SquireBgOption("family_battania_hunter", "一家住在巴旦尼亚的密林里，父亲以打猎为生，是最熟悉这片林子的人。", BgTrait.Valor),
            new SquireBgOption("family_battania_vagabond", "家人被部族逐出后四处漂泊，靠采药、捕鱼和替人做零工糊口。", BgTrait.Mercy),
            new SquireBgOption("family_battania_druid", "家中有长辈是林中传道的德鲁伊，认得草药，也记得旧神的名字。", BgTrait.Mercy),
            new SquireBgOption("family_battania_chieftain", "父亲是部落里说得上话的人，家里从不缺肉食，也从不缺仇家。", BgTrait.Honor),
            new SquireBgOption("family_battania_miner", "一家在山里挖铁矿石，卖给会打造兵器的工匠。", BgTrait.Generosity),
            new SquireBgOption("family_battania_fisher", "住在山间湖边，靠捕鱼和猎水鸟养活一家。", BgTrait.Calculating),
        };

        // ---------- 诺德 Nord（海战 DLC 文化，**当作本体文化正式纳入**） ----------
        // ⚠️ 兼容性：没装海战 DLC 时游戏里不存在 nord 文化，本池**永远不会被命中**，
        //    代码里也没有任何"必须有 nord"的依赖，所以缺席时一切照常。

        private static readonly List<SquireBgOption> _familyNord = new List<SquireBgOption>
        {
            new SquireBgOption("family_nord_landlord", "父亲是诺德首领的亲兵，跟着长船出海，南下劫掠过沿海的村镇。", BgTrait.Valor),
            new SquireBgOption("family_nord_shipwright", "一家在峡湾边造船，父亲能凭龙骨和木料看出这条船扛得住几级风浪。", BgTrait.Honor),
            new SquireBgOption("family_nord_fisher", "家里靠一条小渔船在冰海里讨生活，入了冬也得照常下网。", BgTrait.Generosity),
            new SquireBgOption("family_nord_hunter", "住在北方的密林边上，父亲以猎鹿捕貂为生，一进山就是半个月。", BgTrait.Valor),
            new SquireBgOption("family_nord_farmer", "一家在峡湾边巴掌大的薄地上种大麦，收成好坏全看那一年的天。", BgTrait.Generosity),
            new SquireBgOption("family_nord_trader", "家里有一条商船，往来北方各港口，贩的是毛皮、琥珀和粗铁。", BgTrait.Calculating),
            new SquireBgOption("family_nord_runesmith", "家中有长辈会刻符文、主持祭仪，村人出海前都要来求个平安。", BgTrait.Honor),
            new SquireBgOption("family_nord_thrall", "一家是被掳来的，在主家做活，孩子生下来就带着这个身份。", BgTrait.Mercy),
            new SquireBgOption("family_nord_warband", "父亲跟着首领四处征战，家里的墙上常年挂着盾和斧。", BgTrait.Valor),
            new SquireBgOption("family_nord_vagabond", "家在一场海难里没了，他跟着逃难的人一路南下，什么活都干过。", BgTrait.Mercy),
        };

        // ---------- 一之二、家庭保底池（文化为 null / 空 / 未收录时走这里） ----------
        // 措辞刻意不写具体地貌与族属，与百科抬头的"未知人氏 / 无父无母，流浪成长"保持一致，
        // 避免出现"抬头写未知、正文却说生于帝国乡间"的自相矛盾。

        public static readonly List<SquireBgOption> FamilyGeneric = new List<SquireBgOption>
        {
            new SquireBgOption("family_generic_01", "说不清自己生在何处，打小跟着不知来路的人四处讨生活。", BgTrait.Mercy),
            new SquireBgOption("family_generic_02", "身世早已模糊，只记得小时候是在流民的队伍里长大的。", BgTrait.Generosity),
            new SquireBgOption("family_generic_03", "家在战乱里散了，他连故乡的名字都说不完整。", BgTrait.Valor),
            new SquireBgOption("family_generic_04", "无籍无贯，从小在城镇边角混日子，什么活都做过一点。", BgTrait.Calculating),
            new SquireBgOption("family_generic_05", "只知道自己是被人从废墟里捡回来的，谁也不知道他姓什么。", BgTrait.Honor),
            new SquireBgOption("family_generic_06", "家乡的名字他从不提，问起只说“早没了的地方”。", BgTrait.Honor),
            new SquireBgOption("family_generic_07", "他记事起就在路上，见过的城镇比记得的名字还多。", BgTrait.Calculating),
            new SquireBgOption("family_generic_08", "没人说得清他祖上是做什么的，他自己也从不多讲。", BgTrait.Honor),
            new SquireBgOption("family_generic_09", "小时候被一支过路的队伍收留过，后来队伍散了，他又成了一个人。", BgTrait.Valor),
            new SquireBgOption("family_generic_10", "他是在路边被丢下的，被一个卖炭的老头养到能干活的年纪。", BgTrait.Mercy),
        };

        // ---------- 二、童年（全国通用 6 条） ----------

        public static readonly List<SquireBgOption> Childhood = new List<SquireBgOption>
        {
            new SquireBgOption("child_01", "自幼身子结实，比同龄孩子更早学会骑马放箭，摔了也不哭。", BgTrait.Valor),
            new SquireBgOption("child_02", "小时候常替家里照看弟妹与牲口，性子养得耐心又厚道。", BgTrait.Generosity),
            new SquireBgOption("child_03", "年幼时曾受一位过路人的恩惠，从此把“受人之恩当还”记在心里。", BgTrait.Mercy),
            new SquireBgOption("child_04", "自小就爱蹲在市集边上听人讲价钱，心里早早有了一本账。", BgTrait.Calculating),
            new SquireBgOption("child_05", "童年听得最多的是父亲讲的那些老规矩，做人的分寸比力气更早学会。", BgTrait.Honor),
            new SquireBgOption("child_06", "小时候体弱多病，常被关在屋里，反倒养出一副沉静、爱琢磨的脾性。", BgTrait.Calculating),
            // ↓ Delta = -1 为缺点条目（扣该特质），Delta = 0 为中性条目（只叙述、不投票）
            new SquireBgOption("child_07", "小时候被邻家孩子欺负惯了，学会了低头躲开，不敢还手。", BgTrait.Valor, -1),
            new SquireBgOption("child_08", "曾把打碎陶罐的事推给弟弟，任他挨了一顿打，自己始终没敢认。", BgTrait.Honor, -1),
            new SquireBgOption("child_09", "小时候的事记不太清了，只记得日子过得平淡，没什么可说的。", BgTrait.Mercy, 0),
            new SquireBgOption("child_10", "常跟着大人去集市，替家里卖鸡蛋换盐，早早认得了秤星。", BgTrait.Calculating),
            new SquireBgOption("child_11", "五六岁就学会了生火做饭，大人下地时全靠他看家。", BgTrait.Generosity),
            new SquireBgOption("child_12", "在村口的磨坊边长大，听惯了水轮和石磨的响声。", BgTrait.Honor),
            new SquireBgOption("child_13", "跟着猎户家的孩子满山跑，认得了哪些野果能吃、哪些碰不得。", BgTrait.Valor),
            new SquireBgOption("child_14", "小时候放羊，把走散的羊群从狼口边上赶了回来。", BgTrait.Valor),
            new SquireBgOption("child_15", "村里来的行商教过他几句外地话，他一直记着。", BgTrait.Calculating),
            new SquireBgOption("child_16", "给修道院门口的老乞丐送过饭，母亲也没拦他。", BgTrait.Mercy),
            new SquireBgOption("child_17", "在铁匠铺边上的灰堆里滚大，听惯了锤子敲铁的声音。", BgTrait.Honor),
            new SquireBgOption("child_18", "替生病的母亲熬了整整一个冬天的药，火没断过。", BgTrait.Mercy),
            new SquireBgOption("child_19", "家里的第一双鞋是父亲亲手做的，他一直留到穿不下。", BgTrait.Generosity),
            // ↓ 缺点 / 中性条目
            new SquireBgOption("child_20", "有一年村里闹瘟，家里没了一个弟弟，他从此怕见别人哭。", BgTrait.Valor, -1),
            new SquireBgOption("child_21", "因为家里穷，被同伴们起过很难听的外号，他记了很久。", BgTrait.Mercy, -1),
            new SquireBgOption("child_22", "偷过邻家晒的果干，被发现了也咬死不认。", BgTrait.Honor, -1),
            new SquireBgOption("child_23", "童年的日子都差不多，天亮干活，天黑睡觉。", BgTrait.Mercy, 0),
            new SquireBgOption("child_24", "小时候的事记不清了，只记得家里总有人在叹气。", BgTrait.Calculating, 0),
        };

        // ---------- 三、少年（全国通用 12 条） ----------

        public static readonly List<SquireBgOption> Adolescence = new List<SquireBgOption>
        {
            new SquireBgOption("teen_01", "少年时跟着大人下地干活，一身力气就是在田垄间练出来的。", BgTrait.Generosity),
            new SquireBgOption("teen_02", "半大时替人看护马匹，学会了怎么让烈马服帖。", BgTrait.Valor),
            new SquireBgOption("teen_03", "曾在集市上替家里张罗买卖，渐渐学会了看人、看货、看时机。", BgTrait.Calculating),
            new SquireBgOption("teen_04", "少年时替领主跑腿送信，翻山过河从不误期。", BgTrait.Honor),
            new SquireBgOption("teen_05", "跟村里老猎手进过几次林子，学会了辩足迹、辨风向。", BgTrait.Calculating),
            new SquireBgOption("teen_06", "少年时救过落水的同伴，自己却病了一场。", BgTrait.Mercy),
            new SquireBgOption("teen_07", "跟铁匠当了两年学徒，手掌上的茧比年纪还厚。", BgTrait.Honor),
            new SquireBgOption("teen_08", "曾与邻村少年打过一场群架，赢了，也挨了父亲的鞭子。", BgTrait.Valor),
            new SquireBgOption("teen_09", "少年时被送去读书认字，虽然坐不住，账目倒是记得清楚。", BgTrait.Calculating),
            new SquireBgOption("teen_10", "曾在饥荒年里把口粮分给更小的孩子，自己饿着肚子过了冬。", BgTrait.Generosity),
            new SquireBgOption("teen_11", "少年时替被欺侮的人出过头，虽然自己也挨了打。", BgTrait.Mercy),
            new SquireBgOption("teen_12", "曾在夜里替家里守过院墙，握着木棍直到天亮。", BgTrait.Honor),
            // ↓ 缺点 / 中性条目
            new SquireBgOption("teen_13", "少年时曾被拉去当哨探，远远听见马蹄声就跑了回来，还谎报了军情。", BgTrait.Valor, -1),
            new SquireBgOption("teen_14", "曾偷拿过主家柜里的钱，事后咬死不认。", BgTrait.Honor, -1),
            new SquireBgOption("teen_15", "为几枚铜板给贩子指过路，害得一户人家被拐走了人。", BgTrait.Mercy, -1),
            new SquireBgOption("teen_16", "那几年只是跟着大人干活、吃饭、睡觉，日子没什么起伏。", BgTrait.Mercy, 0),
            new SquireBgOption("teen_17", "少年时的事大多忘了，只记得总是在赶路。", BgTrait.Calculating, 0),
        };

        // ---------- 四、青年（全国通用 19 条） ----------

        public static readonly List<SquireBgOption> Youth = new List<SquireBgOption>
        {
            new SquireBgOption("youth_01", "成年那年前往领主城堡投军，名列征召名册，从此拿起真家伙。", BgTrait.Honor),
            new SquireBgOption("youth_02", "曾随商队走了一趟远门，路上遇过劫匪，也学会了在陌生地方讨生活。", BgTrait.Calculating),
            new SquireBgOption("youth_03", "为替家中还债，跟着一伙佣兵做了半年短工。", BgTrait.Calculating),
            new SquireBgOption("youth_04", "曾在集市上因护着一个陌生的孩子跟兵痞动了手。", BgTrait.Mercy),
            new SquireBgOption("youth_05", "那年乡里遭了匪患，他带头把青壮组织起来守夜。", BgTrait.Valor),
            new SquireBgOption("youth_06", "曾在一场械斗中替同乡挡下刀锋，肩膀上留了道疤。", BgTrait.Honor),
            new SquireBgOption("youth_07", "青年时与人结伴进山采药贩售，走了不少没走过的路。", BgTrait.Calculating),
            new SquireBgOption("youth_08", "曾在荒年里带着家人迁往别处，一路靠变卖杂物撑到落脚。", BgTrait.Generosity),
            new SquireBgOption("youth_09", "那年替一位落魄的旅人引了路，还分给他半袋干粮。", BgTrait.Mercy),
            new SquireBgOption("youth_10", "年轻时曾在赌坊输光过工钱，从此再没碰过骰子。", BgTrait.Calculating),
            new SquireBgOption("youth_11", "曾跟着猎人上山追过一头伤熊，最后放了它。", BgTrait.Mercy),
            new SquireBgOption("youth_12", "那年与邻里争夺水源，他一力主张平分。", BgTrait.Generosity),
            new SquireBgOption("youth_13", "曾在渡口替人撑了半年船，听遍了南北来往的闲话。", BgTrait.Calculating),
            new SquireBgOption("youth_14", "青年时为护住雇主的货，独身守了一夜仓库。", BgTrait.Honor),
            new SquireBgOption("youth_15", "曾在一场火灾里冲进屋里背出老人，自己烧了眉毛。", BgTrait.Valor),
            new SquireBgOption("youth_16", "那年入了领主的卫队，领到第一件像样的锁甲。", BgTrait.Honor),
            new SquireBgOption("youth_17", "曾与同伴出海捕鱼，遇上风浪，靠着掌舵熬了回来。", BgTrait.Valor),
            new SquireBgOption("youth_18", "青年时曾在市集上替一个被诬陷的外乡人辩白。", BgTrait.Mercy),
            new SquireBgOption("youth_19", "那年跟随商队押货，遇劫时把货丢下先救了同伴。", BgTrait.Generosity),
            // ↓ 缺点 / 中性条目
            new SquireBgOption("youth_20", "曾在一场械斗里丢下同乡自己先跑了，过后再没人提这事。", BgTrait.Valor, -1),
            new SquireBgOption("youth_21", "为多拿一份工钱替雇主做过假账，分了钱就走。", BgTrait.Honor, -1),
            new SquireBgOption("youth_22", "曾在荒年里抢过一户人家囤的粮，没管那家人后来怎样。", BgTrait.Mercy, -1),
            new SquireBgOption("youth_23", "贪便宜收过一批来路不明的货，转手卖了，没问出处。", BgTrait.Generosity, -1),
            new SquireBgOption("youth_24", "曾凭一时意气与人打赌跳下深水，差点没上来。", BgTrait.Calculating, -1),
            new SquireBgOption("youth_25", "那几年只是给人做工、混口饭吃，没遇上什么值得说的事。", BgTrait.Mercy, 0),
            new SquireBgOption("youth_26", "青年时跟着队伍走了不少地方，大多记不清了。", BgTrait.Calculating, 0),
            new SquireBgOption("youth_27", "那段日子过得平常，日出而作，日落而息。", BgTrait.Generosity, 0),
        };

        // ---------- 五、成年（全国通用 12 条 · 出发前最大的成就） ----------

        public static readonly List<SquireBgOption> Adulthood = new List<SquireBgOption>
        {
            new SquireBgOption("adult_01", "临行前，他已在乡里有了名号——方圆百里都知道他手上一杆枪使得好。", BgTrait.Valor),
            new SquireBgOption("adult_02", "他曾替领主平息一次乡间械斗，没动刀就把人劝开了。", BgTrait.Mercy),
            new SquireBgOption("adult_03", "他曾攒下一笔钱赎回家中被典当的田产。", BgTrait.Generosity),
            new SquireBgOption("adult_04", "他在一场商队护卫中独自击退过劫匪。", BgTrait.Valor),
            new SquireBgOption("adult_05", "他曾在城镇比武中赢过一回，虽只是乡间的比试。", BgTrait.Honor),
            new SquireBgOption("adult_06", "他曾为村里争回被侵占的公共牧场，从此被乡人信重。", BgTrait.Honor),
            new SquireBgOption("adult_07", "他曾靠一趟远程贩运翻了本，把家里的日子撑了起来。", BgTrait.Calculating),
            new SquireBgOption("adult_08", "他曾在一场瘟疫里挨家照料病人，自己却没倒下。", BgTrait.Mercy),
            new SquireBgOption("adult_09", "他曾替被掳的同乡向山贼付过赎金，钱是自己出的。", BgTrait.Generosity),
            new SquireBgOption("adult_10", "他曾带人追击掠村的匪徒，把抢走的东西夺了回来。", BgTrait.Valor),
            new SquireBgOption("adult_11", "他曾因替人作保而背上债务，却没推脱半分。", BgTrait.Honor),
            new SquireBgOption("adult_12", "他曾在领主征募时第一个应征，替村里抵掉了一批名额。", BgTrait.Generosity),
            // ↓ 缺点 / 中性条目
            new SquireBgOption("adult_13", "临行前他把欠邻里的钱拖着没还，一走了之。", BgTrait.Honor, -1),
            new SquireBgOption("adult_14", "他曾在一次械斗里躲进屋里，直到外面散了才出来。", BgTrait.Valor, -1),
            new SquireBgOption("adult_15", "他曾在饥荒里把自家多余的粮高价卖出，没接济过乡邻。", BgTrait.Generosity, -1),
            new SquireBgOption("adult_16", "出发前他也没做成什么大事，只是把日子一天天过下来了。", BgTrait.Mercy, 0),
            new SquireBgOption("adult_17", "他说不上来自己做过什么值得称道的事。", BgTrait.Honor, 0),
            new SquireBgOption("adult_18", "他曾带着村里人把被洪水冲垮的堤坝修补了一整遍。", BgTrait.Generosity),
            new SquireBgOption("adult_19", "他曾替一位死在路上的行商收了尸，还替他立了块木牌。", BgTrait.Mercy),
            new SquireBgOption("adult_20", "他曾在一场围城里守过半个月的城墙，没退过一步。", BgTrait.Valor),
            new SquireBgOption("adult_21", "他曾靠一手好手艺替家里挣下过半年口粮。", BgTrait.Calculating),
            new SquireBgOption("adult_22", "他曾当着全族的面立过誓，此后没有食言过一次。", BgTrait.Honor),
            // ↓ 缺点 / 中性条目
            new SquireBgOption("adult_23", "他曾为了几袋粮，把知道的山路卖给了过路的强盗。", BgTrait.Honor, -1),
            new SquireBgOption("adult_24", "他说不上有什么成就，只是把一家老小养到了能自立的年纪。", BgTrait.Mercy, 0),
        };

        // ---------- 六、性格句模板 ----------

        private static readonly string[] _personalityPositive =
        {
            "见不得弱者受苦，心肠偏软。",      // Mercy
            "性子里有一股敢豁出去的狠劲。",    // Valor
            "为人重信守诺，宁折不弯。",        // Honor
            "手头有什么都愿意分给别人。",      // Generosity
            "遇事习惯先盘算三遍再动手。",      // Calculating
        };

        private static readonly string[] _personalityNegative =
        {
            "行事果断，不留情面。",            // Mercy 反向
            "遇事先求稳妥，不轻易涉险。",      // Valor 反向
            "为人务实，不太在意虚名。",        // Honor 反向
            "对财物看得很紧，账目分明。",      // Generosity 反向
            "为人直来直去，不擅算计。",        // Calculating 反向
        };

        /// <summary>全项为零时的兜底性格句</summary>
        public const string PersonalityNeutral = "性情平和，不显偏颇。";

        // ---------- 取数接口 ----------

        // ---------- 文化别名表（预留给 mod 文化） ----------

        /// <summary>
        /// 把未收录的文化 id 映射到内置六个池之一。
        /// 将来要给某个 mod 文化写专属家庭段：先加一个 _familyXxx 池，再来这里加一行。
        /// 格式示例：{ "my_mod_culture", "sturgia" },
        /// </summary>
        private static readonly Dictionary<string, string> _cultureAlias =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
            };

        // ---------- 双刃映射（正面条目 → 它的副作用特质） ----------
        // 语义原则：副作用是这段经历带来的【代价】，例如「重信守诺」常常「不擅算计」、
        //          「商贾出身」常常「怯于阵前」、「常年狩猎」常常「对血不那么忌讳」。
        // 未列入本表的正面条目 = 纯正面，无副作用。
        // ⚠️ 调比例只改这张表：想缺点更多就往下加行，想更少就删行，代码一行都不用动。
        // 当前 82 条（约 61% 的正面条目），实测正面:负面 ≈ 1.3 : 1。

        private static readonly Dictionary<string, BgTrait> _negTraitMap = new Dictionary<string, BgTrait>
        {
            // 帝国
            { "family_empire_landlord", BgTrait.Calculating },
            { "family_empire_merchant", BgTrait.Valor },
            { "family_empire_hunter", BgTrait.Mercy },
            { "family_empire_vagabond", BgTrait.Honor },
            // 瓦兰迪亚
            { "family_vlandia_landlord", BgTrait.Mercy },
            { "family_vlandia_merchant", BgTrait.Generosity },
            { "family_vlandia_farmer", BgTrait.Generosity },
            { "family_vlandia_hunter", BgTrait.Honor },
            { "family_vlandia_vagabond", BgTrait.Generosity },
            // 斯特吉亚
            { "family_sturgia_landlord", BgTrait.Calculating },
            { "family_sturgia_merchant", BgTrait.Generosity },
            { "family_sturgia_artisan", BgTrait.Valor },
            { "family_sturgia_hunter", BgTrait.Mercy },
            // 阿塞莱
            { "family_aserai_landlord", BgTrait.Calculating },
            { "family_aserai_merchant", BgTrait.Generosity },
            { "family_aserai_artisan", BgTrait.Honor },
            { "family_aserai_hunter", BgTrait.Mercy },
            // 库塞特
            { "family_khuzait_landlord", BgTrait.Calculating },
            { "family_khuzait_merchant", BgTrait.Generosity },
            { "family_khuzait_hunter", BgTrait.Mercy },
            // 巴旦尼亚
            { "family_battania_merchant", BgTrait.Valor },
            { "family_battania_artisan", BgTrait.Mercy },
            // 保底池（来历不明）
            { "family_generic_01", BgTrait.Valor },
            { "family_generic_03", BgTrait.Calculating },
            { "family_generic_05", BgTrait.Mercy },
            // 童年
            { "child_01", BgTrait.Calculating },
            { "child_03", BgTrait.Valor },
            { "child_04", BgTrait.Honor },
            { "child_05", BgTrait.Valor },
            // 少年
            { "teen_01", BgTrait.Calculating },
            { "teen_03", BgTrait.Valor },
            { "teen_05", BgTrait.Honor },
            { "teen_06", BgTrait.Valor },
            { "teen_07", BgTrait.Mercy },
            { "teen_09", BgTrait.Honor },
            { "teen_12", BgTrait.Mercy },
            // 青年
            { "youth_01", BgTrait.Calculating },
            { "youth_02", BgTrait.Generosity },
            { "youth_03", BgTrait.Honor },
            { "youth_05", BgTrait.Calculating },
            { "youth_06", BgTrait.Mercy },
            { "youth_07", BgTrait.Honor },
            { "youth_09", BgTrait.Generosity },
            { "youth_13", BgTrait.Valor },
            { "youth_15", BgTrait.Calculating },
            { "youth_16", BgTrait.Valor },
            { "youth_17", BgTrait.Mercy },
            // 成年
            { "adult_01", BgTrait.Calculating },
            { "adult_02", BgTrait.Valor },
            { "adult_04", BgTrait.Mercy },
            { "adult_05", BgTrait.Calculating },
            { "adult_06", BgTrait.Mercy },
            { "adult_07", BgTrait.Honor },
            { "adult_08", BgTrait.Valor },
            { "adult_10", BgTrait.Calculating },
            { "adult_11", BgTrait.Calculating },
            // —— 家庭扩充段（每文化 10 条后新增的出身） ——
            { "family_empire_scholar", BgTrait.Valor },
            { "family_empire_legionary", BgTrait.Mercy },
            { "family_empire_acolyte", BgTrait.Calculating },
            { "family_vlandia_knight", BgTrait.Mercy },
            { "family_vlandia_manatarms", BgTrait.Generosity },
            { "family_vlandia_bowman", BgTrait.Calculating },
            { "family_sturgia_boatman", BgTrait.Honor },
            { "family_sturgia_shieldmaiden", BgTrait.Mercy },
            { "family_aserai_caravanguard", BgTrait.Calculating },
            { "family_aserai_scribe", BgTrait.Honor },
            { "family_aserai_waterkeeper", BgTrait.Generosity },
            { "family_khuzait_tanner", BgTrait.Honor },
            { "family_khuzait_horseman", BgTrait.Generosity },
            { "family_battania_druid", BgTrait.Valor },
            { "family_battania_chieftain", BgTrait.Mercy },
            { "family_battania_fisher", BgTrait.Generosity },
            // —— 诺德（海战 DLC 文化） ——
            { "family_nord_landlord", BgTrait.Mercy },
            { "family_nord_shipwright", BgTrait.Calculating },
            { "family_nord_fisher", BgTrait.Valor },
            { "family_nord_hunter", BgTrait.Mercy },
            { "family_nord_trader", BgTrait.Honor },
            { "family_nord_warband", BgTrait.Calculating },
            { "family_generic_07", BgTrait.Honor },
            // —— 童年扩充段 ——
            { "child_10", BgTrait.Valor },
            { "child_11", BgTrait.Calculating },
            { "child_12", BgTrait.Valor },
            { "child_13", BgTrait.Calculating },
            { "child_16", BgTrait.Valor },
            { "child_18", BgTrait.Valor },
            // —— 成年扩充段 ——
            { "adult_18", BgTrait.Calculating },
            { "adult_19", BgTrait.Valor },
            { "adult_20", BgTrait.Mercy },
        };

        /// <summary>取某条目的副作用特质下标；-1 表示这条经历没有副作用（纯正面）</summary>
        public static int GetNegTraitIndex(string optionId)
        {
            if (string.IsNullOrEmpty(optionId)) return -1;
            BgTrait t;
            if (_negTraitMap.TryGetValue(optionId, out t)) return (int)t;
            return -1;
        }

        // ---------- 取数接口 ----------

        /// <summary>
        /// 按文化取家庭段候选池。
        /// isFallback = true 表示文化不可用（null / 空 / 未收录，含 mod 文化），已改走通用保底池。
        /// </summary>
        public static List<SquireBgOption> ResolveFamily(string cultureId, out bool isFallback)
        {
            string key = (cultureId ?? string.Empty).Trim().ToLowerInvariant();
            if (key.Length > 0 && _cultureAlias.ContainsKey(key))
            {
                string mapped = _cultureAlias[key];
                if (!string.IsNullOrEmpty(mapped)) key = mapped.Trim().ToLowerInvariant();
            }

            switch (key)
            {
                case "vlandia": isFallback = false; return _familyVlandia;
                case "sturgia": isFallback = false; return _familySturgia;
                case "aserai": isFallback = false; return _familyAserai;
                case "khuzait": isFallback = false; return _familyKhuzait;
                case "battania": isFallback = false; return _familyBattania;
                case "nord": isFallback = false; return _familyNord;
                case "empire": isFallback = false; return _familyEmpire;
                default: isFallback = true; return FamilyGeneric;
            }
        }

        /// <summary>按倾向取性格句</summary>
        public static string GetPersonalityText(BgTrait trait, bool positive)
        {
            int i = (int)trait;
            if (i < 0 || i >= _personalityPositive.Length) return PersonalityNeutral;
            return positive ? _personalityPositive[i] : _personalityNegative[i];
        }
    }
}
