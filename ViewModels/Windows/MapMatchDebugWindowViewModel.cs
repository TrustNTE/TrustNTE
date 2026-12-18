using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TrustNTE.ViewModels
{
    public partial class MapMatchDebugWindowViewModel : ObservableObject
    {
        [ObservableProperty] private BitmapImage? _mapImage;
        [ObservableProperty] private double _markerX;
        [ObservableProperty] private double _markerY;
        [ObservableProperty] private bool _isMarkerVisible;

        /// <summary>地图上的镜头标记图（YH_UI_map_location.png，黄色箭头，原始指向左）。</summary>
        [ObservableProperty] private BitmapImage? _markerImage;

        /// <summary>
        /// 镜头标记旋转角（度，WPF RotateTransform.Angle：顺时针为正）。
        /// 优先由小地图朝向服务驱动（UpdateHeading）；未收到朝向时才退回相邻两帧坐标差分。
        /// </summary>
        [ObservableProperty] private double _markerAngle;

        /// <summary>是否已收到过小地图朝向。收到后朝向完全接管旋转，坐标差分不再覆盖。</summary>
        private bool _hasHeading;

        /// <summary>资源图默认朝向（度，0=上顺时针）。与 MinimapHeadingConfig.AssetBaseHeadingDeg 一致（270=左）。</summary>
        private const int MarkerAssetBaseHeadingDeg = 270;

        [ObservableProperty] private string _statusText = "等待匹配...";

        /// <summary>true = 1:1 原生瓦片显示（26112²，虚拟加载）；false = 缩略图（2048² 整图自适应）。</summary>
        [ObservableProperty] private bool _isOneToOne;

        /// <summary>绑定到 Viewbox.Stretch：1:1 用 None（原始像素），缩略图用 Uniform（等比适应）。</summary>
        [ObservableProperty] private Stretch _mapStretch = Stretch.Uniform;

        /// <summary>分辨率切换按钮文本。</summary>
        [ObservableProperty] private string _resolutionLabel = "切换到 1:1";

        /// <summary>跟随模式：红点保持在视口中央，地图随坐标自动滚动（仅 1:1 模式生效）。</summary>
        [ObservableProperty] private bool _isFollowMode = true;

        /// <summary>跟随开关按钮文本。</summary>
        [ObservableProperty] private string _followLabel = "跟随：开";

        /// <summary>1:1 瓦片目录（已按 city LUT 转好颜色，与成品大图像素一致）。</summary>
        public string TileDirectory => Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            @"Assets\NTEMaps\Word_maps\主城瓦片");

        /// <summary>地图画布尺寸：1:1 = 26112 原图像素；缩略图 = 2048²。绑定到 Grid.Width/Height。</summary>
        public double MapCanvasSize => IsOneToOne ? FullMapSize : (MapImage?.PixelWidth ?? PreviewDecodeWidth);

        /// <summary>缩略图整图是否可见（1:1 模式由瓦片画布接管）。</summary>
        public bool IsPreviewVisible => !IsOneToOne;

        partial void OnIsOneToOneChanged(bool value)
        {
            OnPropertyChanged(nameof(MapCanvasSize));
            OnPropertyChanged(nameof(IsPreviewVisible));
        }

        partial void OnMapImageChanged(BitmapImage? value)
        {
            OnPropertyChanged(nameof(MapCanvasSize));
        }

        /// <summary>
        /// 红点位置已更新（UI 线程）。视图订阅此事件并滚动 ScrollViewer，
        /// VM 不持有任何控件引用，保持 MVVM 解耦。
        /// 参数 = 当前显示坐标系下的 MarkerX / MarkerY。
        /// </summary>
        public event Action<double, double>? MarkerMoved;

        /// <summary>大地图原始尺寸（匹配服务输出的坐标系）。主城 = 26112 × 26112。</summary>
        private const double FullMapSize = 26112;

        /// <summary>缩略图解码宽度（看全图，内存约 16MB）。</summary>
        private const int PreviewDecodeWidth = 2048;

        // 标记始终保存原图坐标，切换分辨率时按比例重算，不丢失定位。
        private double _fullMarkerX = -1;
        private double _fullMarkerY = -1;
        private int _currentDecodeWidth = PreviewDecodeWidth;
        private bool _loading;

        /// <summary>原图坐标 → 当前显示坐标的缩放系数。1:1 瓦片模式 = 1（原生像素），缩略图 = 26112/2048。</summary>
        private double FullToCurrent => IsOneToOne ? 1.0 : FullMapSize / _currentDecodeWidth;

        public MapMatchDebugWindowViewModel()
        {
            // 默认以 1:1 原生瓦片打开：跟随开时红点居中、地图自动滚到玩家位置。
            // 缩略图仍在后台预加载，点「切换到缩略图」可秒切查看全图。
            IsOneToOne = true;
            MapStretch = Stretch.None;
            ResolutionLabel = "切换到缩略图";
            StatusText = $"1:1 原生瓦片 ({TileMapSize}×{TileMapSize})";
            LoadMarkerImage();
            _ = LoadPreviewAsync();
        }

        /// <summary>
        /// 加载镜头标记图。该图在 csproj 里是 Content（拷到输出目录）而非 WPF Resource，
        /// 故用绝对路径 + OnLoad 解码，不能用 /Assets/... 的 pack URI。
        /// </summary>
        private void LoadMarkerImage()
        {
            string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                @"Assets\NTEMaps\minimapicon\YH_UI_map_location.png");
            if (!File.Exists(path)) return;
            var img = new BitmapImage();
            img.BeginInit();
            img.UriSource = new Uri(path, UriKind.Absolute);
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.EndInit();
            img.Freeze();
            MarkerImage = img;
        }

        /// <summary>
        /// 由小地图朝向服务驱动镜头标记旋转。
        /// headingDegrees 约定 0°=正上、顺时针为正；资源图原始指向左（基准 270°）。
        /// WPF RotateTransform 正角同为顺时针，故旋转角 = 朝向 - 基准角。
        /// 后台线程调用安全：内部切 UI 线程。
        /// </summary>
        public void UpdateHeading(double headingDegrees)
        {
            double angle = headingDegrees - MarkerAssetBaseHeadingDeg;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                _hasHeading = true;
                MarkerAngle = angle;
            });
        }

        /// <summary>缩略图模式加载整图（2048²）。1:1 模式不加载整图，改由瓦片画布按视口加载。</summary>
        private async Task LoadPreviewAsync()
        {
            if (_loading) return;
            _loading = true;

            string mapPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                                          @"Assets\NTEMaps\Word_maps\主城_世界地图_51x51.png");
            if (!File.Exists(mapPath))
            {
                StatusText = $"找不到大地图: {mapPath}";
                _loading = false;
                return;
            }

            try
            {
                if (!IsOneToOne)
                    StatusText = "正在加载缩略图地图 (2048²)...";
                var img = await Task.Run(() =>
                {
                    var b = new BitmapImage();
                    b.BeginInit();
                    b.UriSource = new Uri(mapPath, UriKind.Absolute);
                    b.CacheOption = BitmapCacheOption.OnLoad;
                    b.DecodePixelWidth = PreviewDecodeWidth;
                    b.EndInit();
                    b.Freeze();
                    return b;
                });

                _currentDecodeWidth = PreviewDecodeWidth;
                MapImage = img;
                RecalcMarker();
                if (!IsOneToOne)
                    StatusText = $"缩略图已加载 {img.PixelWidth}×{img.PixelHeight}";
            }
            catch (Exception ex)
            {
                StatusText = $"地图加载失败: {ex.Message}";
            }
            finally
            {
                _loading = false;
            }
        }

        /// <summary>切换 1:1 / 缩略图。两种模式都保留原图坐标的红点，只换显示方式。</summary>
        [RelayCommand]
        private void ToggleResolution()
        {
            IsOneToOne = !IsOneToOne;
            ResolutionLabel = IsOneToOne ? "切换到缩略图" : "切换到 1:1";
            MapStretch = IsOneToOne ? Stretch.None : Stretch.Uniform;

            if (IsOneToOne)
            {
                // 1:1 瓦片模式：不解码整图，直接用原图坐标
                RecalcMarker();
                StatusText = $"1:1 原生瓦片 ({TileMapSize}×{TileMapSize})" +
                             (_fullMarkerX >= 0 ? $" | X={_fullMarkerX:F0}, Y={_fullMarkerY:F0}" : "");
            }
            else
            {
                RecalcMarker();
                StatusText = $"缩略图模式 ({_currentDecodeWidth}²)";
            }
        }

        private const int TileMapSize = 26112;

        /// <summary>切换跟随模式；重新开启时立即把红点滚回中央。</summary>
        [RelayCommand]
        private void ToggleFollow()
        {
            IsFollowMode = !IsFollowMode;
            FollowLabel = IsFollowMode ? "跟随：开" : "跟随：关";
            if (IsFollowMode && IsMarkerVisible)
                MarkerMoved?.Invoke(MarkerX, MarkerY);
        }

        private void RecalcMarker()
        {
            if (_fullMarkerX < 0) return;
            MarkerX = _fullMarkerX / FullToCurrent;
            MarkerY = _fullMarkerY / FullToCurrent;
            IsMarkerVisible = true;
            // 通知视图把视口滚到红点中央（加载/切分辨率/坐标更新都走这里）
            MarkerMoved?.Invoke(MarkerX, MarkerY);
        }

        /// <summary>在地图上标记匹配位置。</summary>
        /// <param name="x">主城原图坐标 X（0~26112）</param>
        /// <param name="y">主城原图坐标 Y（0~26112）</param>
        public void UpdateMarker(double x, double y)
        {
            // 运动方向：相邻两帧原图坐标差分。阈值过滤静止/量化抖动（<5px 不更新朝向）。
            // 注意 x/y 是地图像素(Y 向下)，atan2(dy,dx) 正角=顺时针，恰与 WPF 旋转方向一致。
            // 若已收到小地图朝向，则以朝向为准，跳过差分，避免两种来源打架。
            if (!_hasHeading && _fullMarkerX >= 0)
            {
                double dx = x - _fullMarkerX;
                double dy = y - _fullMarkerY;
                if (Math.Sqrt(dx * dx + dy * dy) >= 5)
                {
                    double angle = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => MarkerAngle = angle);
                }
            }
            _fullMarkerX = x;
            _fullMarkerY = y;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                RecalcMarker();
                string mode = IsOneToOne ? "1:1 原生" : $"{_currentDecodeWidth}²";
                StatusText = $"当前坐标: X={x:F0}, Y={y:F0} (原图) / {MarkerX:F0},{MarkerY:F0} ({mode})";
            });
        }

        public void ClearMarker()
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                IsMarkerVisible = false;
                StatusText = "特征不足，匹配失败";
            });
        }
    }
}
