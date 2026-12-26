using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.Dungeon.Routes;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Dungeon;
using TrustNTE.Services;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class HuntDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = HuntRoute.Targets;

        private readonly HuntDungeonFlow _flow;

        public HuntDungeonViewModel(IConfigService configService, ILogService logService, IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, HuntDungeonFlow flow)
            : base(logService, configService, "自动副本-异象追猎", dispatcherService, laneCoordinator)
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
