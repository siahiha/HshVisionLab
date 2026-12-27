namespace HshVisionLab;

/// <summary>Shows a selected model's filename only after a fresh ten-second mouse dwell.</summary>
internal sealed class DelayedModelToolTip : IDisposable
{
    internal const int RevealDelayMilliseconds = 10_000;
    private readonly ComboBox _combo;
    private readonly Func<bool> _enabled;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = RevealDelayMilliseconds };
    private readonly ToolTip _tip = new() { UseAnimation = false, UseFading = false };
    private Form? _owner;
    private bool _waiting;

    internal static void Attach(ComboBox combo, Func<bool>? enabled = null)
        => _ = new DelayedModelToolTip(combo, enabled ?? (() => true));

    private DelayedModelToolTip(ComboBox combo, Func<bool> enabled)
    {
        _combo = combo;
        _enabled = enabled;
        _timer.Tick += Reveal;
        combo.MouseEnter += Enter;
        combo.MouseLeave += Cancel;
        combo.MouseDown += Cancel;
        combo.KeyDown += Cancel;
        combo.Leave += Cancel;
        combo.DropDown += Cancel;
        combo.SelectedIndexChanged += Cancel;
        combo.VisibleChanged += Cancel;
        combo.EnabledChanged += Cancel;
        combo.Disposed += ControlDisposed;
    }

    private void Enter(object? sender, EventArgs args)
    {
        Cancel(sender, args);
        if (!_enabled() || !_combo.Enabled || !_combo.Visible || _combo.DroppedDown) return;
        var owner = _combo.FindForm();
        if (_owner != owner)
        {
            if (_owner is not null) _owner.Deactivate -= Cancel;
            _owner = owner;
            if (_owner is not null) _owner.Deactivate += Cancel;
        }
        _waiting = true;
        _timer.Start();
    }

    private void Reveal(object? sender, EventArgs args)
    {
        _timer.Stop();
        if (!_waiting) return;
        _waiting = false;
        if (!_enabled() || !_combo.Enabled || !_combo.Visible || _combo.DroppedDown ||
            _owner is null || Form.ActiveForm != _owner ||
            !_combo.ClientRectangle.Contains(_combo.PointToClient(Cursor.Position))) return;
        string name = ModelDisplayNames.OriginalName(_combo.SelectedItem as string ?? "");
        if (name.Length > 0) _tip.Show(name, _combo, 0, _combo.Height + 4, 15_000);
    }

    private void Cancel(object? sender, EventArgs args)
    {
        _waiting = false;
        _timer.Stop();
        _tip.Hide(_combo);
    }

    private void ControlDisposed(object? sender, EventArgs args) => Dispose();

    public void Dispose()
    {
        if (_owner is not null) _owner.Deactivate -= Cancel;
        _timer.Dispose();
        _tip.Dispose();
        _combo.MouseEnter -= Enter;
        _combo.MouseLeave -= Cancel;
        _combo.MouseDown -= Cancel;
        _combo.KeyDown -= Cancel;
        _combo.Leave -= Cancel;
        _combo.DropDown -= Cancel;
        _combo.SelectedIndexChanged -= Cancel;
        _combo.VisibleChanged -= Cancel;
        _combo.EnabledChanged -= Cancel;
        _combo.Disposed -= ControlDisposed;
    }
}
