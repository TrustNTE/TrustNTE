using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class ExperienceDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["合订本", "万花筒", "硬币记"];
        public string[] Difficulties { get; } = ["I", "II", "III", "IV", "V", "VI"];

        public ExperienceDungeonViewModel(IConfigService configService, ILogService logService)
            : base(logService, configService, "经验及甲硬币")
        {
            Config = configService.Load().Dungeon;
        }

        protected override Task ExecuteTaskAsync(CancellationToken token)
        {
            // TODO: 实现经验及甲硬币副本的完整挑战流程。
            _logService.LogWarning("[经验及甲硬币] 功能尚未开发。");
            return Task.CompletedTask;
        }
    }
}
