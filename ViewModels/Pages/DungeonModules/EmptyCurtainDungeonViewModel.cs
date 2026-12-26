using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Dungeon;
using TrustNTE.Services;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class EmptyCurtainDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["钟表把戏", "雕塑展馆", "纬线织机", "守卫萝卜", "精神图谱", "轨道之夜"];
        public string[] Difficulties { get; } = ["I", "II", "III", "IV", "V", "VI"];

        private readonly EmptyCurtainDungeonFlow _flow;

        public EmptyCurtainDungeonViewModel(IConfigService configService, ILogService logService, IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, EmptyCurtainDungeonFlow flow)
            : base(logService, configService, "空幕", dispatcherService, laneCoordinator)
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
