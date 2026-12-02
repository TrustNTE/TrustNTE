using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class PilgrimageDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["墨菲克斯", "永不谢幕的阿拉克涅", "讨债人", "贵腐巢母"];

        public PilgrimageDungeonViewModel(IConfigService configService, ILogService logService)
            : base(logService, configService, "自动副本-异象巡礼")
        {
            Config = configService.Load().Dungeon;
        }

        protected override Task ExecuteTaskAsync(CancellationToken token)
        {
            // TODO: 实现异象巡礼的完整挑战流程。
            _logService.LogWarning("[自动副本-异象巡礼] 功能尚未开发。");
            return Task.CompletedTask;
        }
    }
}
