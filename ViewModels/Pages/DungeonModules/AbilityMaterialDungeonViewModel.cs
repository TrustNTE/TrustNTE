using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class AbilityMaterialDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["小心鸽子", "扑克茶会", "惊喜派对", "心电感应", "越狱艺术"];
        public string[] Difficulties { get; } = ["I", "II", "III", "IV", "V", "VI"];

        public AbilityMaterialDungeonViewModel(IConfigService configService, ILogService logService)
            : base(logService, configService, "异能升级材料")
        {
            Config = configService.Load().Dungeon;
        }

        protected override Task ExecuteTaskAsync(CancellationToken token)
        {
            // TODO: 实现异能升级材料副本的完整挑战流程。
            _logService.LogWarning("[异能升级材料] 功能尚未开发。");
            return Task.CompletedTask;
        }
    }
}
