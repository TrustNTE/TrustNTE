using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Dungeon;
using TrustNTE.Services;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class ArcPlateDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["泡影罐头·苹果核", "泡影罐头·螺旋乐", "泡影罐头·液态梦", "泡影罐头·冷甜点", "泡影罐头·戏剧芯"];
        public string[] Difficulties { get; } = ["I", "II", "III", "IV", "V", "VI"];

        private readonly ArcPlateDungeonFlow _flow;

        public ArcPlateDungeonViewModel(IConfigService configService, ILogService logService, IDispatcherService dispatcherService, TaskLaneCoordinator laneCoordinator, ArcPlateDungeonFlow flow)
            : base(logService, configService, "弧盘突破材料", dispatcherService, laneCoordinator)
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
