using Xunit;

// 功能测试里会涉及进程级静态状态（TranslationService 单例、LogPalette 调色板、System.Text.Json 缓存等），
// 统一关闭并行执行，保证任意单条测试单独跑与整套跑结果一致。
[assembly: CollectionBehavior(DisableTestParallelization = true)]