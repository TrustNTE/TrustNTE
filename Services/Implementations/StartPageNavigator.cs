using System;
using Microsoft.Extensions.DependencyInjection;
using TrustNTE.Services.Interfaces;
using TrustNTE.ViewModels.Pages;
using TrustNTE.Views.Pages;
using Wpf.Ui;

namespace TrustNTE.Services.Implementations
{
    public sealed class StartPageNavigator : IStartPageNavigator
    {
        private readonly INavigationService _navigation;
        private readonly IServiceProvider _provider;

        public StartPageNavigator(INavigationService navigation, IServiceProvider provider)
        {
            _navigation = navigation;
            _provider = provider;
        }

        public void NavigateTo(string target)
        {
            // StartPageViewModel 依赖 IWindowService，而窗口服务又要创建用到本服务的文档/引导窗口，
            // 直接在构造函数里注入 StartPageViewModel 会形成循环依赖，所以这里按需延迟解析。
            _provider.GetService<StartPageViewModel>()?.HandleAppNavigation(target);
            _navigation.Navigate(typeof(StartPage));
        }
    }
}
