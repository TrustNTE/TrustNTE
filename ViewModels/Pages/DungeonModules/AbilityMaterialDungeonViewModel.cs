using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Dungeon;
using TrustNTE.Services;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class AbilityMaterialDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["小心鸽子", "扑克茶会", "惊喜派对", "心电感应", "越狱艺术"];
        public string[] Difficulties { get; } = ["I", "II", "III", "IV", "V", "VI"];

        private readonly AbilityMaterialDungeonFlow _flow;

        public AbilityMaterialDungeonViewModel(IConfigService configService, ILogService logService, IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, AbilityMaterialDungeonFlow flow)
            : base(logService, configService, "异能升级材料", dispatcherService, laneCoordinator)
        {
            Config = BindConfig(c => c.Dungeon, (main, cfg) => main.Dungeon = cfg);
            _flow = flow;
        }

        protected override async Task ExecuteTaskAsync(CancellationToken token)
        {
            await _flow.RunAsync(token);
        }
    }
}
