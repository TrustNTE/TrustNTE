using System;
using TrustNTE.Models;

namespace TrustNTE.Services.Interfaces
{
    public interface IConfigService
    {
        AppConfig Load();
        void Save(AppConfig config);
        void Update(Action<AppConfig> mutateAction);

        /// <summary>
        /// 立即落盘：取消尚未触发的防抖写入，把当前配置同步写入磁盘。
        /// 退出流程必须调用——否则最后一次改动若落在 500ms 防抖窗口内，会随进程一起丢失。
        /// </summary>
        void Flush();
    }
}