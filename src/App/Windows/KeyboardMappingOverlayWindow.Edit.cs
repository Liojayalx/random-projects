using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using IPhoneMirror.App.Localization;
using IPhoneMirror.App.Services;

namespace IPhoneMirror.App.Windows;

// BlueStacks-style editing directly on the mirrored phone: click to add a key spot,
// hover a spot and press a key to change it, Delete to remove, drag to move, Esc to leave.
internal sealed partial class KeyboardMappingOverlayWindow
{
    private Func<KeyboardMappingSettings>? _editCurrent;
    private Func<KeyboardMappingSettings, string?>? _editApply;
    private Action? _editExit;
    private (double X, double Y)? _editPending;
    private bool _editHold;
    private (Guid Id, (double X, double Y) Point)? _editDrag;
    private string? _editError;
    // Why taps would not reach the phone right now (null when control is ready).
    internal string? EditStatus { get; set; }
    internal bool IsEditing => _editApply is not null;
    private bool Interactive => IsPicking || IsEditing;

    internal void BeginEdit(Func<KeyboardMappingSettings> current, Func<KeyboardMappingSettings, string?> apply, Action exit)
    {
        if (_closed) return;
        (_editCurrent, _editApply, _editExit) = (current, apply, exit);
        _editPending = null; _editDrag = null; _editError = null;
        ApplyInputMode();
        Show();
        Activate();
        Focus();
        RefreshDrawing();
    }

    internal void EndEdit()
    {
        if (!IsEditing) return;
        (_editCurrent, _editApply, _editExit) = (null, null, null);
        _editPending = null; _editDrag = null; _editError = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        ApplyInputMode();
        RefreshDrawing();
    }

    private void InitializeEditing()
    {
        MouseMove += (_, e) =>
        {
            if (!IsEditing || IsPicking) return;
            _cursor = Normalize(e.GetPosition(this));
            if (_editDrag is { } drag && _cursor is { } at) _editDrag = (drag.Id, at);
            RefreshDrawing();
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (!IsEditing || IsPicking) return;
            e.Handled = true;
            Activate();
            Focus();
            if (Normalize(e.GetPosition(this)) is not { } at) return;
            if (EntryAt(at) is { } hit)
            {
                _editPending = null;
                _editDrag = (hit.Id, at);
                CaptureMouse();
            }
            else { _editPending = at; _editError = null; }
            RefreshDrawing();
        };
        MouseLeftButtonUp += (_, e) =>
        {
            if (!IsEditing || _editDrag is not { } drag) return;
            e.Handled = true;
            _editDrag = null;
            ReleaseMouseCapture();
            var device = Surface.ToDevice(drag.Point.X, drag.Point.Y);
            Edit(list =>
            {
                var i = list.FindIndex(m => m.Id == drag.Id);
                if (i >= 0) list[i] = list[i] with { X = device.X, Y = device.Y, DeviceCoordinates = true };
            });
        };
        MouseRightButtonDown += (_, e) =>
        {
            if (!IsEditing || _editPending is null) return;
            e.Handled = true;
            AddPending(new MappedKey(0x02, 0, false));
        };
        PreviewKeyDown += (_, e) =>
        {
            if (!IsEditing || IsPicking) return;
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Escape)
            {
                if (_editPending is not null) { _editPending = null; RefreshDrawing(); }
                else _editExit?.Invoke();
                return;
            }
            if (_editPending is not null && key == Key.Tab) { _editHold = !_editHold; RefreshDrawing(); return; }
            if (e.IsRepeat || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return;
            var mapped = ToMappedKey(key);
            if (_editPending is not null) { if (mapped is not null) AddPending(mapped); return; }
            if (_cursor is not { } cursor || EntryAt(cursor) is not { } hit) return;
            if (key is Key.Delete or Key.Back) Edit(list => list.RemoveAll(m => m.Id == hit.Id));
            else if (mapped is not null) Edit(list =>
            {
                var i = list.FindIndex(m => m.Id == hit.Id);
                if (i >= 0) list[i] = list[i] with { Key = mapped };
            });
        };
    }

    private void AddPending(MappedKey key)
    {
        if (_editPending is not { } at) return;
        var device = Surface.ToDevice(at.X, at.Y);
        var action = _editHold ? MappedTouchAction.HoldUntilRelease : MappedTouchAction.Tap;
        if (Edit(list => list.Add(new KeyboardMappingEntry
            { Key = key, Action = action, X = device.X, Y = device.Y, DeviceCoordinates = true })))
            _editPending = null;
        RefreshDrawing();
    }

    // Saves through MainWindow's normal mapping path, which validates conflicts and duplicates.
    private bool Edit(Action<List<KeyboardMappingEntry>> change)
    {
        if (_editCurrent is null || _editApply is null) return false;
        var next = _editCurrent().Clone();
        var list = next.Mappings.ToList();
        change(list);
        next.Mappings = list;
        next.Enabled = true;
        _editError = _editApply(next);
        if (_editError is null) _entries = list;
        RefreshDrawing();
        return _editError is null;
    }

    private double EditScale => Math.Clamp(Math.Min(ActualWidth, ActualHeight) / 400, .8, 1.25);

    private KeyboardMappingEntry? EntryAt((double X, double Y) at)
    {
        var target = Project(at.X, at.Y);
        return _entries.Where(e => e.Enabled)
            .Select(e => (Entry: e, Point: e.DeviceCoordinates ? Surface.ToPreview(e.X, e.Y) : (e.X, e.Y)))
            .Select(e => (e.Entry, Distance: (Project(e.Point.Item1, e.Point.Item2) - target).Length))
            .Where(e => e.Distance < 26 * EditScale)
            .OrderBy(e => e.Distance)
            .Select(e => e.Entry)
            .FirstOrDefault();
    }

    private static MappedKey? ToMappedKey(Key key)
    {
        var vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return null;
        var extended = key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Insert or Key.Delete or
            Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.RightCtrl or Key.RightAlt;
        var mapped = new MappedKey(vk, (int)MapVirtualKeyW((uint)vk, 0), extended);
        return mapped.Validate() is null ? mapped : null;
    }

    private void DrawEdit(DrawingContext dc, Visual visual, Brush accent, Brush background, Brush foreground)
    {
        var scale = EditScale;
        var dpi = VisualTreeHelper.GetDpi(visual).PixelsPerDip;
        FormattedText Text(string text, double size, Brush brush) => new(text, CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), size * scale, brush, dpi);
        if (_editPending is { } pending)
        {
            var at = Project(pending.X, pending.Y);
            dc.DrawEllipse(background, new Pen(accent, 2 * scale) { DashStyle = DashStyles.Dash }, at, 17 * scale, 17 * scale);
            var q = Text("?", 15, accent);
            dc.DrawText(q, new Point(at.X - q.Width / 2, at.Y - q.Height / 2));
        }
        var banner = _editPending is not null
            ? LocalizationService.Format("MappingEditPending", LocalizationService.Get(_editHold ? "MappingEditHold" : "MappingEditTap"))
            : LocalizationService.Get("MappingEditBanner");
        if (EditStatus is { Length: > 0 } status) banner += Environment.NewLine + status;
        if (_editError is { Length: > 0 } error) banner += Environment.NewLine + error;
        var label = Text(banner, 12.5, foreground);
        label.MaxTextWidth = Math.Max(120, ActualWidth - 24 * scale);
        label.TextAlignment = TextAlignment.Center;
        var rect = new Rect((ActualWidth - label.MaxTextWidth) / 2 - 8 * scale, 10 * scale,
            label.MaxTextWidth + 16 * scale, label.Height + 12 * scale);
        dc.DrawRoundedRectangle(background, new Pen(_editError is null && EditStatus is null ? accent : Brushes.OrangeRed, 1.5), rect, 8 * scale, 8 * scale);
        dc.DrawText(label, new Point(rect.X + 8 * scale, rect.Y + 6 * scale));
    }

    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint mapType);
}
