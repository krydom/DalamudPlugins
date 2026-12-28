namespace AutoBeastmaster.Core;

internal static partial class Skill
{
    public const uint Smash = 44879, Capture = 44880, Bite = 44883, Split = 44885;
    public const uint Horn = 44881, Avalanche = 44884, BeastMode = 44886, Mistral = 44887, Spin = 44888,
        Gale = 44889, Release = 44890, Parting = 44891, Borrow = 44895, Beastskin = 44896, Vileskin = 44897,
        Seeds = 44899, Scaleskin = 44901, SoulCrush = 44902, Cheer = 44904, Rally = 44905,
        Risen = 44932, Calamity = 44933, HostileRelease = 47092, Trick = 47093;

    public const uint HornTwo = 44892, HornThree = 44894;
    public static uint HornAction(int slot) => slot switch { 1 => Horn, 2 => HornTwo, 3 => HornThree, _ => 0 };
    public static int HornSlot(uint id) => id switch { Horn => 1, HornTwo => 2, HornThree => 3, _ => 0 };
    public static string HornName(uint action) => action switch
    {
        Horn => "一号兽笛", HornTwo => "二号兽笛", HornThree => "三号兽笛", _ => "未知兽笛"
    };

    // The allow-list also constrains adjusted actions. Never turn a borrowed ability
    // into an uncontrolled dash, ground target or party-targeted cast.
    internal static readonly Dictionary<uint, (int Level, string Name)> Book = new()
    {
        [Smash] = (1, "碎击斩"), [Capture] = (1, "捕获"), [Bite] = (2, "碎咬斧"),
        [Avalanche] = (4, "山崩斧"), [Parting] = (6, "最后一击"), [Mistral] = (8, "寒风斧"),
        [Trick] = (8, "大招"), [Split] = (12, "裂盾劈"), [Spin] = (14, "回旋斧"),
        [Gale] = (16, "风啸斧"), [Release] = (18, "释放"), [HostileRelease] = (18, "释放"),
        [Borrow] = (22, "借用"), [Beastskin] = (22, "百兽肤"), [Vileskin] = (22, "百虫肤"),
        [Seeds] = (22, "草木播种"), [Scaleskin] = (22, "甲鳞肤"), [SoulCrush] = (22, "咒具碎魂"),
        [Rally] = (28, "鼓劲"), [Cheer] = (40, "声援"), [Risen] = (50, "升魔暴落"), [Calamity] = (50, "灾祸天翔")
    };

    public static uint Button(uint id) => id switch
    {
        Risen => Spin,
        Calamity => Gale,
        HostileRelease => Release,
        Beastskin or Vileskin or Seeds or Scaleskin or SoulCrush => BeastMode,
        _ => id
    };

    public static bool OnSelf(uint id) => id is Release or Borrow or Beastskin or Vileskin or Seeds or Scaleskin or Rally or Cheer;
}
