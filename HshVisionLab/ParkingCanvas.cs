using System.Drawing.Drawing2D;

namespace HshVisionLab;

internal sealed class ParkingCanvas : Control
{
    private Bitmap? _image;
    private byte[]? _displayedBytes;
    private IReadOnlyList<ParkingBox> _boxes = [];
    public IReadOnlyList<ParkingBox> ReviewBoxes { get; set; } = [];
    private readonly List<ParkingBox> _visibleBoxes = [];
    public bool PersonMode { get; set; }
    private bool _showVehicleBoxes = true;
    private IReadOnlyDictionary<string, ParkingSpotState> _states = new Dictionary<string, ParkingSpotState>();
    private bool _hasSavedStates;
    private readonly TextBox _nameEditor = new() { Visible = false };
    private string? _dragId;
    private string? _dragSupportId;
    private Point _dragStart;
    private PointF _dragOrigin;
    public List<ParkingSpot> Spots { get; } = [];
    public string? SelectedId { get; private set; }
    public bool Editing { get; set; }
    public bool Placing { get; set; }
    public bool Naming { get; private set; }
    public bool HasImage => _image is not null;
    public bool ShowingLiveImage => HasImage && _displayedBytes is null;
    public DateTime? ImageCapturedUtc { get; private set; }
    public string EnteredName => _nameEditor.Text.Trim();
    public event Action<PointF>? AddRequested;
    public event Action<string>? SpotRequested;
    public event Action? NameAccepted;
    public event Action? NameCancelled;
    public event Action? SelectionChanged;

    public ParkingCanvas()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(22, 24, 29);
        Dock = DockStyle.Fill;
        _nameEditor.AccessibleName = _nameEditor.PlaceholderText = UiLocalization.IsPersian ? "نام جایگاه" : "Spot name";
        _nameEditor.RightToLeft = UiLocalization.IsPersian ? RightToLeft.Yes : RightToLeft.No;
        _nameEditor.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Enter) NameAccepted?.Invoke();
            else NameCancelled?.Invoke();
        };
        Controls.Add(_nameEditor);
    }

    public static Bitmap DecodeJpeg(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        using var decoded = Image.FromStream(stream);
        return new Bitmap(decoded);
    }

    public void ShowLiveFrame(Bitmap image, DateTime capturedUtc)
    {
        _image?.Dispose();
        _image = image;
        ImageCapturedUtc = capturedUtc;
        _displayedBytes = null;
        Invalidate();
    }

    public void ShowSampleImage(ParkingSample? sample)
    {
        ReviewBoxes = [];
        if (!ShowingLiveImage && ReferenceEquals(_displayedBytes, sample?.Jpeg)) return;
        Bitmap? next = sample?.Jpeg is { Length: > 0 } bytes ? DecodeJpeg(bytes) : null;
        _image?.Dispose();
        _image = next;
        _displayedBytes = sample?.Jpeg;
        ImageCapturedUtc = sample?.CapturedAtUtc;
        PositionEditor();
        Invalidate();
    }

    public void ShowDetections(ParkingSample? sample)
    {
        _boxes = sample is { Status: "ok" } ? sample.Boxes : [];
        _states = sample?.Spots.ToDictionary(s => s.Id) ?? new();
        _hasSavedStates = sample?.Spots.Any(s => s.SavedAtUtc.HasValue) == true;
        UpdateVisibleBoxes();
    }

    public void SetVehicleBoxesVisible(bool visible)
    {
        _showVehicleBoxes = visible;
        UpdateVisibleBoxes();
    }

    private void UpdateVisibleBoxes()
    {
        _visibleBoxes.Clear();
        if (_showVehicleBoxes)
        {
            foreach (var box in _boxes)
                if (Editing || Spots.Count == 0 || Spots.Exists(s => box.Contains(s) || s.SupportPoints?.Any(p => p.X >= box.X && p.X <= box.X + box.Width &&
                    p.Y >= box.Y && p.Y <= box.Y + box.Height) == true)) _visibleBoxes.Add(box);
        }
        Invalidate();
    }

    public void SetSpots(IEnumerable<ParkingSpot> spots)
    {
        Spots.Clear();
        Spots.AddRange(spots);
        UpdateVisibleBoxes();
        SelectSpot(null);
    }

    public void AddSpot(ParkingSpot spot)
    {
        Spots.Add(spot);
        UpdateVisibleBoxes();
    }

    public void RemoveSpot(ParkingSpot spot)
    {
        Spots.Remove(spot);
        UpdateVisibleBoxes();
    }

    public void SelectSpot(string? id)
    {
        SelectedId = id;
        SelectionChanged?.Invoke();
        Invalidate();
    }

    public void OpenNameEditor(ParkingSpot spot)
    {
        if (!Naming || SelectedId != spot.Id) _nameEditor.Text = spot.Name;
        Naming = true;
        SelectSpot(spot.Id);
        PositionEditor();
        _nameEditor.Show();
        _nameEditor.Focus();
        _nameEditor.SelectAll();
    }

    public void CloseNameEditor()
    {
        Naming = false;
        _nameEditor.Hide();
        Invalidate();
    }

    public void FocusName() => _nameEditor.Focus();

    private void PositionEditor()
    {
        if (!Naming || Spots.FirstOrDefault(s => s.Id == SelectedId) is not { } spot) return;
        var bounds = ImageBounds;
        if (bounds.IsEmpty) bounds = ClientRectangle;
        if (bounds.IsEmpty) return;
        Point at = LocationInImage(spot, bounds);
        int width = Math.Min(LogicalToDeviceUnits(152), bounds.Width);
        int gap = LogicalToDeviceUnits(10);
        int x = at.X + gap + width <= bounds.Right ? at.X + gap : at.X - gap - width;
        int y = at.Y - gap - _nameEditor.Height;
        if (y < bounds.Top) y = at.Y + gap;
        _nameEditor.SetBounds(Math.Clamp(x, bounds.Left, bounds.Right - width),
            Math.Clamp(y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - _nameEditor.Height)), width, _nameEditor.Height);
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); PositionEditor(); }

    private Rectangle ImageBounds => _image is null ? Rectangle.Empty : MainForm.GetDisplayedImageRect(_image.Size, ClientSize);

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Rectangle bounds = ImageBounds;
        if (_image is null && !Editing && _hasSavedStates) bounds = ClientRectangle;
        if (bounds.IsEmpty) return;
        var g = e.Graphics;
        if (_image is not null) g.DrawImage(_image, bounds);
        g.SetClip(bounds);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (Editing)
        {
            using var reviewPen = new Pen(Color.Orange, 2) { DashStyle = DashStyle.Dash };
            foreach (var b in ReviewBoxes)
                g.DrawRectangle(reviewPen, bounds.X + (float)b.X * bounds.Width, bounds.Y + (float)b.Y * bounds.Height,
                    (float)b.Width * bounds.Width, (float)b.Height * bounds.Height);
        }
        if (!Editing || !ShowingLiveImage)
        {
            using var boxPen = new Pen(Color.DeepSkyBlue, 2);
            foreach (var b in _visibleBoxes)
                g.DrawRectangle(boxPen, bounds.X + (float)b.X * bounds.Width, bounds.Y + (float)b.Y * bounds.Height,
                    (float)b.Width * bounds.Width, (float)b.Height * bounds.Height);
        }
        foreach (var spot in Spots)
        {
            Point at = LocationInImage(spot, bounds);
            if (Editing || SelectedId == spot.Id)
                foreach (var support in spot.SupportPoints ?? [])
                {
                    Point sub = LocationInImage(support.X, support.Y, bounds);
                    g.DrawLine(Pens.SlateGray, at, sub);
                    g.FillEllipse(Brushes.DeepSkyBlue, sub.X - 3, sub.Y - 3, 6, 6);
                    g.DrawEllipse(Pens.White, sub.X - 3, sub.Y - 3, 6, 6);
                }
            string? state = Editing ? null : _states.GetValueOrDefault(spot.Id)?.State;
            Brush brush = state switch { "occupied" => Brushes.OrangeRed, "empty" => Brushes.MediumSeaGreen, _ => Brushes.SlateGray };
            if (SelectedId == spot.Id) g.DrawEllipse(Pens.Gold, at.X - 9, at.Y - 9, 18, 18);
            g.FillEllipse(brush, at.X - 6, at.Y - 6, 12, 12);
            g.DrawEllipse(Pens.White, at.X - 6, at.Y - 6, 12, 12);
            if (Naming && SelectedId == spot.Id) continue;
            string label = LabelText(spot);
            TextRenderer.DrawText(g, label, Font, LabelBounds(label, at, bounds).Location, Color.White, Color.FromArgb(36, 39, 45));
        }
        g.ResetClip();
    }

    private string LabelText(ParkingSpot spot)
    {
        if (Editing) return spot.Name;
        var state = _states.GetValueOrDefault(spot.Id);
        string label = $"{spot.Name} · {ParkingForm.StateText(state?.State, PersonMode)}";
        return state?.SavedAtUtc is null ? label : label + " · " + ParkingForm.L("Last recorded", "آخرین وضعیت ثبت‌شده");
    }

    private Rectangle LabelBounds(string label, Point at, Rectangle bounds)
    {
        Size textSize = TextRenderer.MeasureText(label, Font);
        int x = at.X + 8 + textSize.Width <= bounds.Right ? at.X + 8 : at.X - 8 - textSize.Width;
        int y = at.Y - textSize.Height >= bounds.Top ? at.Y - textSize.Height : at.Y + 8;
        x = Math.Clamp(x, bounds.Left, Math.Max(bounds.Left, bounds.Right - textSize.Width));
        y = Math.Clamp(y, bounds.Top, Math.Max(bounds.Top, bounds.Bottom - textSize.Height));
        return new(x, y, textSize.Width, textSize.Height);
    }

    private static Point LocationInImage(ParkingSpot spot, Rectangle bounds) =>
        LocationInImage(spot.X, spot.Y, bounds);
    private static Point LocationInImage(double x, double y, Rectangle bounds) =>
        new(bounds.Left + (int)Math.Round(x * (bounds.Width - 1)), bounds.Top + (int)Math.Round(y * (bounds.Height - 1)));

    private static PointF Normalize(Point at, Rectangle bounds) =>
        new(Math.Clamp((at.X - bounds.Left) / (float)Math.Max(1, bounds.Width - 1), 0, 1),
            Math.Clamp((at.Y - bounds.Top) / (float)Math.Max(1, bounds.Height - 1), 0, 1));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Rectangle bounds = ImageBounds;
        if (e.Button != MouseButtons.Left || !bounds.Contains(e.Location)) return;
        _dragSupportId = null;
        if (Editing && !Placing)
            foreach (var spot in Spots.AsEnumerable().Reverse())
                foreach (var support in spot.SupportPoints ?? [])
                {
                    Point p = LocationInImage(support.X, support.Y, bounds);
                    if (Math.Abs(p.X - e.X) > 6 || Math.Abs(p.Y - e.Y) > 6) continue;
                    SpotRequested?.Invoke(spot.Id);
                    if (SelectedId != spot.Id) return;
                    _dragId = spot.Id; _dragSupportId = support.Id; _dragStart = e.Location;
                    _dragOrigin = new((float)support.X, (float)support.Y);
                    Capture = true;
                    return;
                }
        var hit = Spots.LastOrDefault(s =>
        {
            Point p = LocationInImage(s, bounds);
            return Math.Abs(p.X - e.X) <= 11 && Math.Abs(p.Y - e.Y) <= 11;
        });
        hit ??= Spots.LastOrDefault(s => (!Naming || s.Id != SelectedId) &&
            LabelBounds(LabelText(s), LocationInImage(s, bounds), bounds).Contains(e.Location));
        if (hit is null)
        {
            if (Editing && Placing) AddRequested?.Invoke(Normalize(e.Location, bounds));
            else if (Editing)
            {
                NameAccepted?.Invoke();
                if (!Naming) SelectSpot(null);
            }
            return;
        }
        SpotRequested?.Invoke(hit.Id);
        if (!Editing || SelectedId != hit.Id) return;
        _dragId = hit.Id;
        _dragStart = e.Location;
        _dragOrigin = new((float)hit.X, (float)hit.Y);
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!Editing || _dragId is null || ImageBounds.IsEmpty) return;
        int index = Spots.FindIndex(s => s.Id == _dragId);
        if (index < 0) return;
        int dx = e.X - _dragStart.X, dy = e.Y - _dragStart.Y;
        Size threshold = SystemInformation.DragSize;
        if (Math.Abs(dx) < threshold.Width / 2 && Math.Abs(dy) < threshold.Height / 2) return;
        if (_dragSupportId is not null)
        {
            var spot = Spots[index];
            double x = Math.Clamp(_dragOrigin.X + dx / (double)Math.Max(1, ImageBounds.Width - 1), 0, 1);
            double y = Math.Clamp(_dragOrigin.Y + dy / (double)Math.Max(1, ImageBounds.Height - 1), 0, 1);
            if (x == spot.X && y == spot.Y || spot.SupportPoints!.Any(p => p.Id != _dragSupportId && p.X == x && p.Y == y)) return;
            Spots[index] = spot with { SupportPoints = spot.SupportPoints!.Select(p => p.Id == _dragSupportId ? p with { X = x, Y = y } : p).ToArray() };
            UpdateVisibleBoxes();
            return;
        }
        Spots[index] = Spots[index] with
        {
            X = Math.Clamp(_dragOrigin.X + dx / (double)Math.Max(1, ImageBounds.Width - 1), 0, 1),
            Y = Math.Clamp(_dragOrigin.Y + dy / (double)Math.Max(1, ImageBounds.Height - 1), 0, 1)
        };
        PositionEditor();
        UpdateVisibleBoxes();
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Capture = false; _dragId = null; }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) _dragId = null; }
    protected override void Dispose(bool disposing) { if (disposing) _image?.Dispose(); base.Dispose(disposing); }
}
