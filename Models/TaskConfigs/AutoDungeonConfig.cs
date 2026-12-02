using CommunityToolkit.Mvvm.ComponentModel;

namespace TrustNTE.Models.TaskConfigs
{
    public partial class AutoDungeonConfig : ObservableObject
    {
        [ObservableProperty] private bool _useDenoisingSolution = false;
        [ObservableProperty] private double _challengeCount = 1;

        [ObservableProperty] private string _experienceTarget = "合订本";
        [ObservableProperty] private string _experienceDifficulty = "I";

        [ObservableProperty] private string _abilityMaterialTarget = "小心鸽子";
        [ObservableProperty] private string _abilityMaterialDifficulty = "I";

        [ObservableProperty] private string _arcPlateTarget = "泡影罐头·苹果核";
        [ObservableProperty] private string _arcPlateDifficulty = "I";

        [ObservableProperty] private string _emptyCurtainTarget = "钟表把戏";
        [ObservableProperty] private string _emptyCurtainDifficulty = "I";

        [ObservableProperty] private string _pilgrimageTarget = "墨菲克斯";
        [ObservableProperty] private string _huntTarget = "音霸魔王";
    }
}
