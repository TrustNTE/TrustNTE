using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TrustNTE.ViewModels;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using WPoint = System.Windows.Point;

namespace TrustNTE.Views
{
    public partial class ImageEditorWindow : Wpf.Ui.Controls.FluentWindow
    {
        private ScreenshotEditorViewModel? Vm => DataContext as ScreenshotEditorViewModel;
        private WPoint? _selStart;                 // 框选起点(图像像素坐标)
        private WPoint? _panLast;                  // 移动画布平移起点
        private (int Ox, int Oy)? _moveGrabOffset; // ★③ 移动选区:抓取点相对选区左上角的偏移

        public ImageEditorWindow()
        {
            InitializeComponent();
            Loaded += (_, _) => HookVm();
            Closed += (_, _) => UnhookVm();
        }

        // ============ VM 事件挂钩(选区重绘) ============
        private ScreenshotEditorViewModel? _hooked;

        private void HookVm()
        {
            var vm = Vm;
            if (vm == null || _hooked == vm) return;
            _hooked = vm;
            vm.SelectionVisualChanged += RedrawSel;
            vm.PropertyChanged += Vm_PropertyChanged;
            RedrawSel();
        }

        private void UnhookVm()
        {
            var vm = _hooked;
            _hooked = null;
            if (vm == null) return;
            vm.SelectionVisualChanged -= RedrawSel;
            vm.PropertyChanged -= Vm_PropertyChanged;
        }

        private void Vm_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ScreenshotEditorViewModel.Scale))
            {
                RedrawSel();
            }
            // 图像被替换(裁剪 / 载入图片 / 撤销)后,清理拖动残留状态
            else if (e.PropertyName == nameof(ScreenshotEditorViewModel.EditorImage))
            {
                ResetDragState();
            }
        }

        /// <summary>图像替换(裁剪/载入/撤销)后:清拖动起点、释放鼠标捕获、重绘常驻选区。</summary>
        private void ResetDragState()
        {
            _selStart = null;
            _panLast = null;
            _moveGrabOffset = null;   // ★③ 移动选区状态一并清理
            if (EditorEventGrid.IsMouseCaptured)
                EditorEventGrid.ReleaseMouseCapture();
            RedrawSel();
        }

        // ============ 选区常驻绘制(虚线框/圆 + 反选遮罩) ============
        private void RedrawSel()
        {
            var vm = _hooked ?? Vm;
            if (vm == null) return;

            HideInv();

            if (vm.SelRectPx is not { } r || vm.EditorImage == null)
            {
                if (_selStart == null)
                    SelRect.Visibility = SelEllipse.Visibility = Visibility.Collapsed;
                return;
            }

            double s = vm.Scale;
            double ix = vm.EditorImage.PixelWidth * s, iy = vm.EditorImage.PixelHeight * s;
            double x = r.X * s, y = r.Y * s, w = r.Width * s, h = r.Height * s;

            if (vm.SelInverted)
            {
                ShowInv(InvTop, 0, 0, ix, Math.Max(0, y));
                ShowInv(InvBottom, 0, y + h, ix, Math.Max(0, iy - (y + h)));
                ShowInv(InvLeft, 0, y, Math.Max(0, x), h);
                ShowInv(InvRight, x + w, y, Math.Max(0, ix - (x + w)), h);
            }

            if (vm.SelIsCircle)
            {
                SelRect.Visibility = Visibility.Collapsed;
                SelEllipse.Visibility = Visibility.Visible;
                SelEllipse.SetValue(Canvas.LeftProperty, x);
                SelEllipse.SetValue(Canvas.TopProperty, y);
                SelEllipse.Width = w;
                SelEllipse.Height = h;
            }
            else
            {
                SelEllipse.Visibility = Visibility.Collapsed;
                SelRect.Visibility = Visibility.Visible;
                SelRect.SetValue(Canvas.LeftProperty, x);
                SelRect.SetValue(Canvas.TopProperty, y);
                SelRect.Width = w;
                SelRect.Height = h;
            }
        }

        private void ShowInv(System.Windows.Shapes.Rectangle el, double x, double y, double w, double h)
        {
            if (w <= 0.5 || h <= 0.5) { el.Visibility = Visibility.Collapsed; return; }
            el.SetValue(Canvas.LeftProperty, x);
            el.SetValue(Canvas.TopProperty, y);
            el.Width = w;
            el.Height = h;
            el.Visibility = Visibility.Visible;
        }

        private void HideInv() =>
            InvTop.Visibility = InvBottom.Visibility = InvLeft.Visibility = InvRight.Visibility = Visibility.Collapsed;

        // ============ 坐标换算(基准 = ImageHost,图片与画布共同原点) ============
        private (int px, int py, bool ok) Hit(MouseEventArgs e)
        {
            var vm = Vm;
            if (vm?.EditorImage == null || vm.Scale <= 0) return (0, 0, false);
            var pos = e.GetPosition(ImageHost);
            int px = (int)(pos.X / vm.Scale);
            int py = (int)(pos.Y / vm.Scale);
            return (px, py, px >= 0 && py >= 0
                         && px < vm.EditorImage.PixelWidth
                         && py < vm.EditorImage.PixelHeight);
        }

        // ★② 共用的选区几何计算:MouseMove 预览与 MouseUp 最终结果调用同一方法,
        //    保证预览是正圆、松手后还是正圆,不会变形。
        //    - 普通拖动:自由矩形/椭圆
        //    - 按住 Shift:宽高取相同值(正方形/正圆),保留拖动方向
        //    - 限制选区不超出图片边界
        private (int x, int y, int w, int h) CalcSelRect(WPoint start, int px, int py, bool shift, ScreenshotEditorViewModel vm)
        {
            int sx = (int)start.X, sy = (int)start.Y;
            int imgW = vm.EditorImage!.PixelWidth, imgH = vm.EditorImage!.PixelHeight;
            int dx = px - sx, dy = py - sy;

            if (shift)
            {
                int side = Math.Max(Math.Abs(dx), Math.Abs(dy));
                // 边长限制:从起点出发,沿拖动方向最多到图片边缘
                int maxSide = Math.Min(
                    dx >= 0 ? imgW - sx : sx,      // 向左拖:左边缘最多到 x=0
                    dy >= 0 ? imgH - sy : sy);     // 向上拖:上边缘最多到 y=0
                side = Math.Clamp(side, 0, Math.Max(0, maxSide));
                dx = Math.Sign(dx) * side;
                dy = Math.Sign(dy) * side;
            }
            else
            {
                // 自由矩形:限制不超出图片
                dx = Math.Clamp(dx, -sx, imgW - sx);
                dy = Math.Clamp(dy, -sy, imgH - sy);
            }

            int x = Math.Min(sx, sx + dx), y = Math.Min(sy, sy + dy);
            return (x, y, Math.Abs(dx), Math.Abs(dy));
        }

        // ★② 拖框预览绘制(MoveMove 预览专用,统一形状切换逻辑)
        private void DrawPreview(int x, int y, int w, int h, double scale)
        {
            var el = IsCircleTool ? (FrameworkElement)SelEllipse : SelRect;
            var other = IsCircleTool ? (FrameworkElement)SelRect : SelEllipse;
            other.Visibility = Visibility.Collapsed;
            el.Visibility = Visibility.Visible;
            el.SetValue(Canvas.LeftProperty, x * scale);
            el.SetValue(Canvas.TopProperty, y * scale);
            el.Width = w * scale;
            el.Height = h * scale;
        }

        private bool IsCircleTool => Vm?.IsCircleTool == true;
        private bool IsMoveTool => Vm?.IsMoveTool == true;
        private bool IsMoveSelTool => Vm?.IsMoveSelectionTool == true;   // ★③
        private bool IsPickTool => Vm?.IsPickTool == true;
        private bool IsFillTool => Vm?.IsFillTool == true;

        // ============ 滚轮缩放(★④ 以鼠标位置为锚点) ============
        private void EditorScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var vm = Vm;
            if (vm?.EditorImage == null) return;
            e.Handled = true;

            // 1) 缩放前:记录鼠标在视口中的位置 + 鼠标指向的图像像素坐标
            var mouse = e.GetPosition(EditorScroll);
            var imgPos = e.GetPosition(ImageHost);
            double px = imgPos.X / vm.Scale, py = imgPos.Y / vm.Scale;

            // 2) 计算新比例(与放大/缩小按钮相同的 0.5~8 限幅)
            double newScale = e.Delta > 0 ? Math.Min(8.0, vm.Scale * 1.2)
                                          : Math.Max(0.5, vm.Scale / 1.2);
            if (Math.Abs(newScale - vm.Scale) < 1e-9) return;
            vm.Scale = newScale;   // 触发布局重算 + 选区重绘

            // 3) 布局更新后回设滚动偏移:让刚才那个图像像素仍停留在鼠标下面
            EditorScroll.UpdateLayout();
            double newImgW = vm.EditorImage.PixelWidth * newScale;
            double newImgH = vm.EditorImage.PixelHeight * newScale;
            double vpW = EditorScroll.ViewportWidth, vpH = EditorScroll.ViewportHeight;

            // 图片超出视口才需要滚动;小于视口时 WPF 自动居中,不动偏移
            if (newImgW > vpW)
                EditorScroll.ScrollToHorizontalOffset(px * newScale - mouse.X);
            if (newImgH > vpH)
                EditorScroll.ScrollToVerticalOffset(py * newScale - mouse.Y);
        }

        // ============ 鼠标按下 ============
        private void EditorGrid_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var vm = Vm;
            if (vm == null || e.ClickCount != 1) return;

            // 移动画布:平移
            if (IsMoveTool)
            {
                _panLast = e.GetPosition(EditorScroll);
                EditorEventGrid.CaptureMouse();
                return;
            }

            var (px, py, ok) = Hit(e);

            // ★③ 移动选区:点在已有选区内才开始拖动,只改 X/Y
            if (IsMoveSelTool)
            {
                if (!ok || vm.SelRectPx is not { } r ||
                    px < r.X || py < r.Y || px >= r.X + r.Width || py >= r.Y + r.Height)
                    return; // 点在选区外:不动作

                _moveGrabOffset = (px - r.X, py - r.Y);
                EditorEventGrid.CaptureMouse();
                return;
            }

            if (!ok) return;

            if (IsPickTool) { vm.PickAt(px, py); return; }
            if (IsFillTool) { vm.FillAt(px, py); return; }

            // 矩形/圆形:开始拖框
            _selStart = new WPoint(px, py);
            EditorEventGrid.CaptureMouse();
        }

        // ============ 鼠标移动 ============
        private void EditorGrid_MouseMove(object sender, MouseEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;

            // 移动画布:平移
            if (_panLast != null && e.LeftButton == MouseButtonState.Pressed)
            {
                var cur = e.GetPosition(EditorScroll);
                EditorScroll.ScrollToHorizontalOffset(EditorScroll.HorizontalOffset - (cur.X - _panLast.Value.X));
                EditorScroll.ScrollToVerticalOffset(EditorScroll.VerticalOffset - (cur.Y - _panLast.Value.Y));
                _panLast = cur;
                return;
            }

            // ★③ 移动选区:拖动时只改 X/Y,宽高与形状不变;
            //    直接取相对 ImageHost 的坐标(允许鼠标短暂拖出图外,由 MoveSelectionTo 内部 Clamp 收敛)
            if (IsMoveSelTool && _moveGrabOffset != null && e.LeftButton == MouseButtonState.Pressed)
            {
                var p = e.GetPosition(ImageHost);
                var (ox, oy) = _moveGrabOffset.Value;
                vm.MoveSelectionTo((int)(p.X / vm.Scale) - ox, (int)(p.Y / vm.Scale) - oy);
                return;
            }

            var (px, py, ok) = Hit(e);
            if (ok) vm.OnImageMouseMove(px, py); // 放大镜读数

            // ★② 矩形/圆形拖框预览:与 MouseUp 共用 CalcSelRect(含 Shift 等比、边界限制)
            if (_selStart != null && e.LeftButton == MouseButtonState.Pressed && ok)
            {
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                var (x, y, w, h) = CalcSelRect(_selStart.Value, px, py, shift, vm);
                DrawPreview(x, y, w, h, vm.Scale);
            }
        }

        // ============ 鼠标松开 ============
        private void EditorGrid_MouseUp(object sender, MouseButtonEventArgs e)
        {
            var vm = Vm;
            if (vm == null) return;

            EditorEventGrid.ReleaseMouseCapture();

            if (_panLast != null) { _panLast = null; return; }

            // ★③ 移动选区结束:坐标已在拖动过程中实时提交,无需额外处理
            if (_moveGrabOffset != null) { _moveGrabOffset = null; return; }

            if (_selStart != null)
            {
                var start = _selStart.Value;   // 先存起点
                _selStart = null;              // 再置空

                var (px, py, ok) = Hit(e);
                if (ok)
                {
                    // ★② 最终结果与预览共用同一计算,Shift 状态以松开瞬间为准
                    bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                    var (x, y, w, h) = CalcSelRect(start, px, py, shift, vm);
                    if (w > 1 && h > 1)
                        vm.CompleteRect(x, y, w, h, IsCircleTool);
                    else
                        RedrawSel(); // 太小 → 恢复常驻选区显示
                }
                else RedrawSel();
            }
        }

        private void EditorGrid_MouseLeave(object sender, MouseEventArgs e) { }

        // ============ 快捷键 ============
        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.T && Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && Vm != null)
            {
                Vm.AutoCropCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && Vm != null)
            {
                Vm.ClearSelCommand.Execute(null);
                e.Handled = true;
            }
        }
    }
}
