using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ScanHunter.App.ViewModels;

namespace ScanHunter.App.Views;

/// <summary>ページ一覧の並べ替え。つかんで動かす間は入る場所に線を出し、端に近づくと一覧を送る。</summary>
internal sealed class PageDragger
{
    private const double StartDistance = 6, EdgeZone = 40, ScrollStep = 14;

    private readonly ListBox _list;
    private readonly Control _line;
    private readonly Action<PageItem, int> _move;
    private readonly DispatcherTimer _scroll;
    private PageItem? _page;
    private Control? _grabbed;
    private Point _start, _now;
    private bool _dragging;
    private int _insertAt;

    public PageDragger(ListBox list, Control line, Action<PageItem, int> move)
    {
        (_list, _line, _move) = (list, line, move);
        _scroll = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => ScrollNearEdge());
        _scroll.Stop();
        list.AddHandler(InputElement.PointerPressedEvent, Pressed, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, Moved, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerReleasedEvent, Released, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => { if (_dragging) End(); });
        list.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (_dragging && e.Key == Key.Escape) { End(); e.Handled = true; } }, RoutingStrategies.Tunnel);
    }

    private void Pressed(object? sender, PointerPressedEventArgs e)
    {
        End();
        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed || e.Source is not Visual v) return;
        // チェックボックスとスクロールバーは、いつもの動きのままにする
        if (v.FindAncestorOfType<CheckBox>(true) != null || v.FindAncestorOfType<ListBoxItem>(true) is not { DataContext: PageItem page } item) return;
        (_page, _grabbed, _start) = (page, item, e.GetPosition(_list));
    }

    private void Moved(object? sender, PointerEventArgs e)
    {
        if (_page == null) return;
        _now = e.GetPosition(_list);
        if (!_dragging)
        {
            var d = _now - _start;
            if (d.X * d.X + d.Y * d.Y < StartDistance * StartDistance) return;
            _dragging = true;
            e.Pointer.Capture(_list);
            _list.Focus();
            _list.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
            _grabbed!.Opacity = 0.4;
            _scroll.Start();
        }
        ShowPlace();
        e.Handled = true;
    }

    private void Released(object? sender, PointerReleasedEventArgs e)
    {
        var (page, dragging, at) = (_page, _dragging, _insertAt);
        End();
        if (!dragging) return;
        e.Pointer.Capture(null);
        e.Handled = true;
        _move(page!, at);
    }

    private void End()
    {
        if (_dragging)
        {
            _list.Cursor = null;
            _grabbed!.Opacity = 1;
            _line.IsVisible = false;
            _scroll.Stop();
        }
        (_page, _grabbed, _dragging) = (null, null, false);
    }

    /// <summary>指している位置から、どのページの前に入るかを決めて線を置く。</summary>
    private void ShowPlace()
    {
        double? y = null;
        for (var i = 0; i < _list.ItemCount; i++)
        {
            // 画面の外のページには実体がない
            if (_list.ContainerFromIndex(i) is not { } c || c.TranslatePoint(default, _list) is not { } top) continue;
            if (_now.Y < top.Y + c.Bounds.Height / 2) { (_insertAt, y) = (i, top.Y); break; }
            (_insertAt, y) = (i + 1, top.Y + c.Bounds.Height);
        }
        _line.IsVisible = y != null;
        if (y != null) _line.RenderTransform = new Avalonia.Media.TranslateTransform(0, Math.Clamp(y.Value - 2, 0, Math.Max(0, _list.Bounds.Height - 4)));
    }

    private void ScrollNearEdge()
    {
        if (!_dragging || _list.Scroll is not { } s) return;
        var by = _now.Y < EdgeZone ? -ScrollStep : _now.Y > _list.Bounds.Height - EdgeZone ? ScrollStep : 0;
        var to = Math.Clamp(s.Offset.Y + by, 0, Math.Max(0, s.Extent.Height - s.Viewport.Height));
        if (to == s.Offset.Y) return;
        s.Offset = s.Offset.WithY(to);
        _list.UpdateLayout();
        ShowPlace();
    }
}
