using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class EmptyCurtainDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["钟表把戏", "雕塑展馆", "纬线织机", "守卫萝卜", "精神图谱", "轨道之夜"];
        public string[] Difficulties { get; } = ["I", "II", "III", "IV", "V", "VI"];

        public EmptyCurtainDungeonViewModel(IConfigService configService, ILogService logService)
            : base(logService, configService, "空幕")
        {
            Config = configService.Load().Dungeon;
        }

        protected override Task ExecuteTaskAsync(CancellationToken token)
        {
            // TODO: 实现空幕副本的完整挑战流程。
            _logService.LogWarning("[空幕] 功能尚未开发。");
            return Task.CompletedTask;
        }
    }
}
