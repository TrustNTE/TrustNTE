using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class ArcPlateDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["泡影罐头·苹果核", "泡影罐头·螺旋乐", "泡影罐头·液态梦", "泡影罐头·冷甜点", "泡影罐头·戏剧芯"];
        public string[] Difficulties { get; } = ["I", "II", "III", "IV", "V", "VI"];

        public ArcPlateDungeonViewModel(IConfigService configService, ILogService logService)
            : base(logService, configService, "弧盘突破材料")
        {
            Config = configService.Load().Dungeon;
        }

        protected override Task ExecuteTaskAsync(CancellationToken token)
        {
            // TODO: 实现弧盘突破材料副本的完整挑战流程。
            _logService.LogWarning("[弧盘突破材料] 功能尚未开发。");
            return Task.CompletedTask;
        }
    }
}
