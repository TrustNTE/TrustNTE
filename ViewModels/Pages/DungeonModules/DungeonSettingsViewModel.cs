using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Interfaces;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class DungeonSettingsViewModel
    {
        public AutoDungeonConfig Config { get; }

        public DungeonSettingsViewModel(IConfigService configService)
        {
            Config = configService.Load().Dungeon;
        }
    }
}
