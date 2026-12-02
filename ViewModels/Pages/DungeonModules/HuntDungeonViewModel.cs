using System.Threading;
using System.Threading.Tasks;
using TrustNTE.Models.TaskConfigs;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages.TaskModules;

namespace TrustNTE.ViewModels.Pages.DungeonModules
{
    public sealed class HuntDungeonViewModel : TaskModuleViewModelBase
    {
        public AutoDungeonConfig Config { get; }
        public string[] Targets { get; } = ["音霸魔王", "无首铁驭", "塞润尼缇", "黑之书", "海囚", "囿巢鸟", "珽蝶"];

        public HuntDungeonViewModel(IConfigService configService, ILogService logService)
            : base(logService, configService, "自动副本-异象追猎")
        {
            Config = configService.Load().Dungeon;
        }

        protected override Task ExecuteTaskAsync(CancellationToken token)
        {
            // TODO: 实现异象追猎的完整挑战流程。
            _logService.LogWarning("[自动副本-异象追猎] 功能尚未开发。");
            return Task.CompletedTask;
        }
    }
}
