namespace HshVisionLab;

internal sealed partial class ParkingForm : Form
{
    private readonly ParkingStore _store;
    private readonly ParkingSampler _sampler;
    private readonly ParkingHistoryStore _history;
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 58, IntegralHeight = false };
    private readonly ParkingCanvas _canvas = new();
    private readonly Label _status = new() { Dock = DockStyle.Top, Height = 30, TextAlign = ContentAlignment.MiddleCenter };
    private readonly TableLayoutPanel _fields = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4, Padding = new Padding(6) };
    private readonly CameraPropertiesEditor _cameraProperties;
    private readonly Panel _workspace = new() { Dock = DockStyle.Fill, Padding = new Padding(6) };
    private readonly TabControl _editTabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage _cameraTab = new(UiLocalization.T("Camera properties")), _processingTab = new(UiLocalization.T("Processing"));
    private readonly ComboBox _models = Choice(), _target = Choice(), _inputSizes = Choice();
    private readonly ComboBox _spotPicker = Choice();
    private readonly NumericUpDown _interval = new() { Minimum = 1, Maximum = 3600, Value = 5 };
    private readonly NumericUpDown _occupiedConfirmations = new() { Minimum = 1, Maximum = int.MaxValue };
    private readonly NumericUpDown _emptyConfirmations = new() { Minimum = 1, Maximum = int.MaxValue };
    private readonly NumericUpDown _ambiguityTimeout = new() { Minimum = 0, Maximum = 3600, Value = ParkingCamera.DefaultAmbiguityTimeoutSeconds };
    private readonly CheckBox _showVehicleBoxes = new() { AutoSize = true, Checked = true };
    private readonly NumericUpDown _confidence = new() { Minimum = 0.01M, Maximum = 1, DecimalPlaces = 2, Increment = .05M, Value = .30M };
    private readonly FlowLayoutPanel _footer = Actions(DockStyle.Bottom);
    private readonly Button _create, _edit, _delete, _viewHistory, _place, _refresh, _remove, _save, _cancel;
    private readonly Font _bold;
    private readonly Image _cameraIcon = MaterialIconRenderer.Create("videocam", Color.LightSkyBlue, 22);
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 750 };
    private CancellationTokenSource? _preview;
    private CancellationTokenSource? _live;
    private long? _lastLiveArrival;
    private long _nextLiveAttempt;
    private Form? _monitorOwner;
    private ParkingCamera? _draft;
    private ParkingSample? _displayed;
    private ParkingSample? _lastMonitorSample;
    private bool _loading;
    private bool _showSettings;
    private bool _viewingHistory;
    private readonly Label _modelLabel, _occupiedLabel, _emptyLabel;
    private sealed record ChoiceItem(string Id, string Name) { public override string ToString() => Name; }
    private sealed record InputSizeItem(int Size) { public override string ToString() => $"{Size} × {Size}"; }

    internal static string L(string english, string persian) => UiLocalization.IsPersian ? persian : english;
    internal static string StateText(string? state, bool person = false) => state switch
    {
        "occupied" => person ? L("Present", "حاضر") : L("Occupied", "پُر"),
        "empty" => person ? L("Absent", "غایب") : L("Empty", "خالی"), _ => L("Unknown", "نامشخص")
    };

    internal ParkingForm(ParkingStore store, ParkingSampler sampler, ParkingHistoryStore history, Func<CameraRuntime[]> sharedCameras)
    {
        _store = store;
        _sampler = sampler;
        _history = history;
        Text = UiLocalization.T("Parking control");
        Font = new Font(UiLocalization.FontFamily, UiLocalization.DefaultFontSize);
        _bold = new Font(Font.FontFamily, Font.Size + 1.5f, FontStyle.Bold);
        BackColor = Color.FromArgb(34, 37, 45);
        ForeColor = Color.WhiteSmoke;
        MinimumSize = new Size(860, 500);
        Size = new Size(1100, 690);
        StartPosition = FormStartPosition.CenterParent;
        var sidebar = new Panel { Dock = DockStyle.Right, Width = 260, Padding = new Padding(6) };
        _create = Command(_footer, "Create", "ایجاد", () => Edit(null));
        _edit = Command(_footer, "Edit", "ویرایش", () => Edit(Selected));
        _delete = Command(_footer, "Delete", "حذف", async () => await DeleteCameraAsync());
        _viewHistory = Command(_footer, "History", "تاریخچه", ShowHistory);
        _list.BackColor = Color.FromArgb(43, 46, 55);
        _list.ForeColor = ForeColor;
        _list.DrawItem += DrawCamera;
        _list.SelectedIndexChanged += (_, _) => { if (!_loading && _draft is null) ShowCamera(); };
        sidebar.Controls.Add(_list);
        _cameraProperties = new CameraPropertiesEditor(sharedCameras: sharedCameras, parkingTest: TestCameraSourceAsync);
        _cameraProperties.SourceChanged += InvalidatePreview;
        _cameraTab.Controls.Add(_cameraProperties);
        _cameraTab.BackColor = _processingTab.BackColor = BackColor;
        _cameraTab.ForeColor = _processingTab.ForeColor = ForeColor;
        _editTabs.RightToLeft = UiLocalization.IsPersian ? RightToLeft.Yes : RightToLeft.No;
        _editTabs.RightToLeftLayout = UiLocalization.IsPersian;
        _editTabs.TabPages.AddRange([_cameraTab, _processingTab]);
        _processingTab.Controls.Add(_fields);
        _fields.RightToLeft = UiLocalization.IsPersian ? RightToLeft.Yes : RightToLeft.No;
        _fields.ColumnStyles.Add(new(SizeType.AutoSize));
        _fields.ColumnStyles.Add(new(SizeType.Percent, 50));
        _fields.ColumnStyles.Add(new(SizeType.AutoSize));
        _fields.ColumnStyles.Add(new(SizeType.Percent, 50));
        AddField("Monitoring type", "نوع رصد", _target, 0, 0);
        _modelLabel = AddField("Vehicle detection model", "مدل تشخیص خودرو", _models, 2, 0);
        ModelComboBoxNames.Configure(_models, "VehicleDetection");
        AddField("Interval (s)", "فاصلهٔ بررسی (ثانیه)", _interval, 0, 1);
        AddField("Confidence", "حداقل اطمینان", _confidence, 2, 1);
        _occupiedLabel = AddField("Checks to confirm occupied", "تعداد بررسی برای تأیید پُر شدن", _occupiedConfirmations, 0, 2);
        _emptyLabel = AddField("Checks to confirm empty", "تعداد بررسی برای تأیید خالی شدن", _emptyConfirmations, 2, 2);
        _showVehicleBoxes.Text = L("Show vehicle boxes", "نمایش کادر خودروها");
        _target.Items.AddRange([new ChoiceItem(ParkingTarget.Vehicle, L("Vehicle", "خودرو")), new ChoiceItem(ParkingTarget.Person, L("Person", "انسان"))]);
        AddField("Ambiguity timeout (s; 0: immediate)", "مهلت ابهام (ثانیه؛ ۰: بدون مهلت)", _ambiguityTimeout, 0, 3);
        _fields.Controls.Add(_showVehicleBoxes, 2, 3);
        _fields.SetColumnSpan(_showVehicleBoxes, 2);
        AddField("Input size (pixels)", "اندازهٔ ورودی (پیکسل)", _inputSizes, 0, 4);
        _inputSizes.RightToLeft = RightToLeft.No;
        _showVehicleBoxes.CheckedChanged += (_, _) => _canvas.SetVehicleBoxesVisible(_showVehicleBoxes.Checked);
        _models.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            SetInputSizes((_inputSizes.SelectedItem as InputSizeItem)?.Size ?? 0);
            InvalidatePreview();
        };
        _inputSizes.SelectedIndexChanged += (_, _) => InvalidatePreview();
        _confidence.ValueChanged += (_, _) => InvalidatePreview();
        _place = Command(_footer, "Define parking spots", "تعریف جای پارک", BeginPlacement);
        _target.SelectedIndexChanged += (_, _) => { SetTargetLabels(); InvalidatePreview(); };
        _place.BackColor = Color.FromArgb(0, 100, 170);
        _refresh = Command(_footer, "Refresh image", "تازه‌سازی تصویر", async () => await RefreshDraftAsync());
        InitializeDiscovery();
        _spotPicker.Width = 105;
        _spotPicker.AccessibleName = L("Spot", "جایگاه");
        _spotPicker.SelectionChangeCommitted += (_, _) =>
        {
            if (_spotPicker.SelectedItem is ChoiceItem item) OpenSpot(item.Id);
        };
        _footer.Controls.Add(_spotPicker);
        _remove = Command(_footer, "Delete spot", "حذف جایگاه", async () => await DeleteSpotAsync());
        _save = Command(_footer, "Save", "ذخیره", Save);
        _cancel = Command(_footer, "Cancel", "انصراف", EndEdit);
        _canvas.AddRequested += AddSpot;
        _canvas.SpotRequested += OpenSpot;
        _canvas.NameAccepted += () => { if (FinishName()) { _canvas.SelectSpot(null); _canvas.Focus(); } };
        _canvas.NameCancelled += CancelName;
        _canvas.SelectionChanged += UpdateCommands;
        _workspace.Controls.Add(_canvas);
        _workspace.Controls.Add(_editTabs);
        _workspace.Controls.Add(_status);
        _workspace.Controls.Add(_footer);
        _editTabs.SelectedIndexChanged += (_, _) =>
        {
            if (_loading) return;
            if (_editTabs.SelectedTab == _cameraTab) CancelPreview();
            UpdateCommands();
            if (_editTabs.SelectedTab == _processingTab && !_canvas.HasImage && _cameraProperties.SelectedSource.Length > 0) _ = RefreshDraftAsync();
        };
        Controls.Add(_workspace);
        Controls.Add(sidebar);
        _poll.Tick += (_, _) => { UpdateMonitoring(); if (_poll.Enabled) ShowCurrentSample(); };
        Load += (_, _) =>
        {
            _monitorOwner = Owner;
            if (_monitorOwner is not null)
            {
                _monitorOwner.Resize += MonitoringVisibilityChanged;
                _monitorOwner.VisibleChanged += MonitoringVisibilityChanged;
            }
        };
        VisibleChanged += MonitoringVisibilityChanged;
        Resize += MonitoringVisibilityChanged;
        EnabledChanged += MonitoringVisibilityChanged;
        ReloadList(null);
    }

    private static ComboBox Choice() => new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private void SetInputSizes(int selectedSize)
    {
        _inputSizes.Items.Clear();
        foreach (int size in VehicleModelCatalog.InputSizes(_models.SelectedItem as string ?? ""))
            _inputSizes.Items.Add(new InputSizeItem(size));
        _inputSizes.SelectedItem = _inputSizes.Items.Cast<InputSizeItem>().FirstOrDefault(item => item.Size == selectedSize);
        if (_inputSizes.SelectedIndex < 0 && _inputSizes.Items.Count > 0) _inputSizes.SelectedIndex = 0;
        _inputSizes.Enabled = _inputSizes.Items.Count > 0;
    }
    internal static FlowLayoutPanel Actions(DockStyle dock) => new()
    {
        Dock = dock, AutoSize = true, Padding = new(2), WrapContents = true,
        FlowDirection = UiLocalization.IsPersian ? FlowDirection.LeftToRight : FlowDirection.RightToLeft
    };
    internal static Button Command(FlowLayoutPanel row, string en, string fa, Action action)
    {
        var b = new Button { AutoSize = true, Text = L(en, fa), BackColor = Color.FromArgb(61, 65, 76),
            ForeColor = Color.White, FlatStyle = FlatStyle.Flat, MinimumSize = new Size(60, 28), Margin = new Padding(2) };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (_, _) => action();
        row.Controls.Add(b);
        return b;
    }
    private Label AddField(string en, string fa, Control input, int col, int row)
    {
        var label = new Label { Text = L(en, fa), AutoSize = true, Anchor = AnchorStyles.Left };
        input.AccessibleName = label.Text;
        input.Dock = DockStyle.Fill;
        _fields.Controls.Add(label, col, row);
        _fields.Controls.Add(input, col + 1, row);
        return label;
    }
    private ParkingCamera? Selected => _list.SelectedItem as ParkingCamera;
    private void DrawCamera(object? sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || _list.Items[e.Index] is not ParkingCamera camera) return;
        e.DrawBackground();
        bool rtl = UiLocalization.IsPersian;
        Rectangle b = e.Bounds;
        e.Graphics.DrawImage(_cameraIcon, rtl ? b.Right - 33 : b.Left + 8, b.Top + 16, 22, 22);
        var text = new Rectangle(b.Left + (rtl ? 8 : 38), b.Top + 5, Math.Max(1, b.Width - 48), 25);
        var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
            (rtl ? TextFormatFlags.Right | TextFormatFlags.RightToLeft : TextFormatFlags.Left);
        TextRenderer.DrawText(e.Graphics, camera.Name, _bold, text, e.ForeColor, flags);
        text.Offset(0, 23);
        TextRenderer.DrawText(e.Graphics, $"{camera.Spots.Length} {(camera.TargetType == ParkingTarget.Person ? L("spots", "جایگاه") : L("parking spots", "جای پارک"))}", Font, text, e.ForeColor, flags);
        e.DrawFocusRectangle();
    }
    private void ReloadList(string? selectedId)
    {
        _loading = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var camera in _store.Cameras) _list.Items.Add(camera);
        _list.SelectedItem = _list.Items.Cast<ParkingCamera>().FirstOrDefault(c => c.Id == selectedId) ??
            _list.Items.Cast<ParkingCamera>().FirstOrDefault();
        _list.EndUpdate();
        _loading = false;
        ShowCamera();
    }
    private void SetTargetLabels()
    {
        bool person = (_target.SelectedItem as ChoiceItem)?.Id == ParkingTarget.Person;
        _canvas.PersonMode = person;
        _models.AccessibleName = _modelLabel.Text = person ? L("Person detection model", "مدل تشخیص انسان") : L("Vehicle detection model", "مدل تشخیص خودرو");
        _occupiedConfirmations.AccessibleName = _occupiedLabel.Text = person ? L("Checks to confirm presence", "تعداد بررسی برای تأیید حضور") : L("Checks to confirm occupied", "تعداد بررسی برای تأیید پُر شدن");
        _emptyConfirmations.AccessibleName = _emptyLabel.Text = person ? L("Checks to confirm absence", "تعداد بررسی برای تأیید غیبت") : L("Checks to confirm empty", "تعداد بررسی برای تأیید خالی شدن");
        _showVehicleBoxes.Text = person ? L("Show person boxes", "نمایش کادر افراد") : L("Show vehicle boxes", "نمایش کادر خودروها");
        _place.Text = person ? L("Define spots", "تعریف جایگاه") : L("Define parking spots", "تعریف جای پارک");
    }

    private void ShowCamera()
    {
        StopLive();
        _canvas.CloseNameEditor();
        _canvas.Editing = false;
        _canvas.Placing = false;
        _target.SelectedIndex = Selected?.TargetType == ParkingTarget.Person ? 1 : 0;
        _showVehicleBoxes.Checked = Selected?.ShowVehicleBoxes ?? true;
        _canvas.SetSpots(Selected?.Spots ?? []);
        _displayed = null;
        _lastMonitorSample = null;
        _canvas.ShowDetections(null);
        _canvas.ShowSampleImage(null);
        if (Selected is { } camera)
        {
            try { DisplaySample(_history.ReadInitialSample(camera)); }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Parking checkpoints unavailable ({0}).", ex.GetType().Name);
            }
        }
        ShowCurrentSample();
        UpdateCommands();
        UpdateMonitoring();
    }

    private void MonitoringVisibilityChanged(object? sender, EventArgs e) => UpdateMonitoring();

    private void ShowHistory()
    {
        if (_draft is not null || Selected is not { } camera) return;
        using var dialog = new ParkingHistoryForm(_history, camera);
        _viewingHistory = true;
        UpdateMonitoring();
        try { dialog.ShowDialog(this); }
        finally
        {
            _viewingHistory = false;
            if (!Disposing && !IsDisposed) ShowCamera();
        }
    }

    private void UpdateMonitoring()
    {
        if (Disposing || IsDisposed || !IsHandleCreated || !Visible || !Enabled || WindowState == FormWindowState.Minimized ||
            Owner is { Visible: false } || Owner?.WindowState == FormWindowState.Minimized ||
            _viewingHistory || _draft is not null || Selected is not { Enabled: true } camera)
        {
            _poll.Stop();
            StopLive();
            return;
        }
        _poll.Start();
        if (_live is not null || Environment.TickCount64 < _nextLiveAttempt) return;
        _live = new CancellationTokenSource();
        _ = WatchLiveAsync(camera, _live);
    }

    private void StopLive()
    {
        var previous = _live;
        _live = null;
        _lastLiveArrival = null;
        _nextLiveAttempt = 0;
        previous?.Cancel();
    }

    private async Task WatchLiveAsync(ParkingCamera camera, CancellationTokenSource request)
    {
        try
        {
            // Pull the next frame only after displaying this one. The source retains just its latest JPEG.
            await foreach (var frame in _sampler.WatchLiveAsync(camera, request.Token))
            {
                var image = await Task.Run(() => ParkingCanvas.DecodeJpeg(frame.Jpeg), request.Token);
                if (request.IsCancellationRequested)
                {
                    image.Dispose();
                    break;
                }
                bool first = !_canvas.ShowingLiveImage || !_lastLiveArrival.HasValue;
                _canvas.ShowLiveFrame(image, frame.CapturedUtc);
                _lastLiveArrival = Environment.TickCount64;
                if (first) UpdateSampleStatus();
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception) { /* Camera and decoder diagnostics can contain source credentials. */ }
        finally
        {
            if (ReferenceEquals(_live, request))
            {
                _live = null;
                _nextLiveAttempt = Environment.TickCount64 + 3000;
            }
            request.Dispose();
        }
    }
    private void ShowCurrentSample()
    {
        if (Selected is not { } camera) { _status.Text = ""; return; }
        var sample = _sampler.GetSample(camera);
        if (!ReferenceEquals(sample, _lastMonitorSample))
        {
            _lastMonitorSample = sample;
            DisplaySample(sample.WithPendingCheckpoints(_displayed));
        }
        else DisplaySample(_displayed);
    }
    private void DisplaySample(ParkingSample? sample)
    {
        if (!ReferenceEquals(sample, _displayed))
        {
            _canvas.ShowDetections(sample);
            _displayed = sample;
        }
        if (_draft is not null || _lastLiveArrival is not long arrived || Environment.TickCount64 - arrived > 4000)
            _canvas.ShowSampleImage(sample);
        UpdateSampleStatus();
    }
    private void UpdateSampleStatus()
    {
        _status.Tag = null;
        var sample = _displayed;
        DateTime? last = _draft is not null ? _canvas.ImageCapturedUtc : sample?.CapturedAtUtc ?? sample?.LastSuccessUtc;
        string time = last?.ToLocalTime().ToString("G") ?? "—";
        string title = _draft is not null ? L("Image", "تصویر") : L("Last check", "آخرین بررسی");
        if (_draft is null && _canvas.HasImage && !_canvas.ShowingLiveImage)
            title = L("Sampled image", "تصویر آخرین بررسی");
        string status = $"{title}  {time}";
        if (_draft is null && _canvas.ShowingLiveImage) status = $"{L("Live", "زنده")}   ·   {status}";
        if (sample?.Status != "ok" && (_draft is null || !_canvas.HasImage)) status += $"   ·   {SampleStatus(sample?.Status)}";
        if (_draft is null && sample is { Spots.Count: > 0 } &&
            (sample.Status == "ok" || sample.Spots.Any(s => s.SavedAtUtc.HasValue)))
        {
            int occupied = sample.Spots.Count(s => s.State == "occupied");
            int empty = sample.Spots.Count(s => s.State == "empty");
            int unknown = sample.Spots.Count - occupied - empty;
            status += $"   ·   {occupied} {StateText("occupied", _canvas.PersonMode)}   {empty} {StateText("empty", _canvas.PersonMode)}   {unknown} {StateText("unknown")}";
        }
        _status.Text = status;
    }
    private string SampleStatus(string? status) => status switch
    {
        "restored" => L("Last recorded", "آخرین وضعیت ثبت‌شده"),
        "disabled" => L("Disabled", "غیرفعال"),
        "unlicensed" => L("License unavailable", "مجوز در دسترس نیست"),
        "busy" => L("Busy", "مشغول"),
        "stale" => L("Stale sample", "نمونهٔ قدیمی"),
        "unavailable" when _draft is null => L("Check unavailable", "بررسی در دسترس نیست"),
        "unavailable" => L("Image unavailable", "تصویر در دسترس نیست"),
        _ => StateText(null)
    };
    private void Edit(ParkingCamera? camera, bool showSettings = true)
    {
        if (_draft is not null) return;
        _loading = true;
        _showSettings = showSettings;
        _draft = camera ?? new ParkingCamera { SourceKind = "rtsp", Model = "" };
        UpdateMonitoring();
        _target.SelectedIndex = _draft.TargetType == ParkingTarget.Person ? 1 : 0;
        _cameraProperties.LoadParking(_draft, camera is null);
        _editTabs.SelectedTab = _cameraTab;
        _models.Items.Clear();
        _models.Items.Add(new ChoiceItem("", L("None", "بدون مدل")));
        foreach (var m in VehicleModelCatalog.Enumerate().Where(m => m.Capability == "VehicleDetection")) _models.Items.Add(m.Name);
        if (_draft.Model.Length > 0 && !_models.Items.Contains(_draft.Model)) _models.Items.Add(_draft.Model);
        _models.SelectedItem = _draft.Model;
        if (_models.SelectedIndex < 0) _models.SelectedIndex = 0;
        SetInputSizes(_draft.InputSize);
        _interval.Value = Math.Clamp(_draft.IntervalSeconds, (int)_interval.Minimum, (int)_interval.Maximum);
        _occupiedConfirmations.Value = Math.Max(1, _draft.OccupiedConfirmations);
        _emptyConfirmations.Value = Math.Max(1, _draft.EmptyConfirmations);
        _ambiguityTimeout.Value = Math.Clamp(_draft.AmbiguityTimeoutSeconds, 0, 3600);
        _showVehicleBoxes.Checked = _draft.ShowVehicleBoxes;
        _confidence.Value = Math.Clamp((decimal)_draft.Confidence, _confidence.Minimum, _confidence.Maximum);
        _canvas.Editing = true;
        _canvas.SetSpots(_draft.Spots);
        UpdateSpotPicker();
        if (camera is null || !_canvas.HasImage) DisplaySample(camera is null ? null : _sampler.GetSample(camera));
        else UpdateSampleStatus();
        _loading = false;
        UpdateCommands();
        if (showSettings) _cameraProperties.SelectNextControl(null, true, true, true, true);
        if (!showSettings && !_canvas.HasImage && _cameraProperties.SelectedSource.Length > 0)
            _ = RefreshDraftAsync();
    }
    private void UpdateCommands()
    {
        bool editing = _draft is not null;
        bool showTabs = editing && _showSettings;
        bool showSpots = !showTabs || _editTabs.SelectedTab == _processingTab;
        Control canvasParent = showTabs ? _processingTab : _workspace;
        if (_canvas.Parent != canvasParent)
        {
            canvasParent.Controls.Add(_canvas);
            canvasParent.Controls.SetChildIndex(_canvas, 0);
        }
        _editTabs.Visible = showTabs;
        _status.Visible = showSpots || _status.Tag is true;
        _place.Visible = showSpots && (editing || Selected is not null);
        _place.Enabled = !_canvas.Placing;
        _save.Visible = _cancel.Visible = editing;
        _refresh.Visible = editing && showSpots;
        _list.Enabled = _create.Visible = !editing;
        _viewHistory.Visible = _edit.Visible = _delete.Visible = !editing && Selected is not null;
        _remove.Visible = editing && showSpots && _canvas.SelectedId is not null;
        _canvas.Cursor = _canvas.Placing ? Cursors.Cross : Cursors.Default;
        _spotPicker.Visible = editing && showSpots && _canvas.Spots.Count > 0;
        _spotPicker.SelectedItem = _spotPicker.Items.Cast<ChoiceItem>().FirstOrDefault(s => s.Id == _canvas.SelectedId);
        _refresh.Enabled = editing && _preview is null;
        UpdateDiscoveryCommands(showSpots);
    }
    private void UpdateSpotPicker()
    {
        _spotPicker.Items.Clear();
        foreach (var spot in _canvas.Spots)
            _spotPicker.Items.Add(new ChoiceItem(spot.Id, spot.Name.Length > 0 ? spot.Name : L("New spot", "جایگاه جدید")));
    }
    private ParkingCamera ReadFields() => _cameraProperties.ApplyTo(_draft!) with
    {
        TargetType = ((ChoiceItem)_target.SelectedItem!).Id,
        Model = _models.SelectedItem as string ?? "",
        InputSize = (_inputSizes.SelectedItem as InputSizeItem)?.Size ?? 0,
        IntervalSeconds = (int)_interval.Value, Confidence = (float)_confidence.Value,
        OccupiedConfirmations = (int)_occupiedConfirmations.Value, EmptyConfirmations = (int)_emptyConfirmations.Value,
        AmbiguityTimeoutSeconds = (int)_ambiguityTimeout.Value,
        ShowVehicleBoxes = _showVehicleBoxes.Checked,
        Spots = _canvas.Spots.ToArray()
    };

    private Task<byte[]?> TestCameraSourceAsync(CancellationToken token)
    {
        var source = _store.PrepareSourceTest(_cameraProperties.ApplyTo(_draft!));
        return Task.Run(() => _sampler.TestSourceAsync(source, token), token);
    }
    private void Save()
    {
        if (_draft is null || !FinishName()) return;
        if (_showSettings && _cameraProperties.ValidationError() is string error)
        {
            _editTabs.SelectedTab = _cameraTab;
            _status.Text = error;
            _status.Visible = true;
            return;
        }
        try
        {
            var camera = _showSettings ? ReadFields() : _draft with { Spots = _canvas.Spots.ToArray() };
            var saved = _draft.Revision == 0 ? _store.Create(camera) : _store.Update(_draft.Id, camera);
            EndEdit(saved.Id);
        }
        catch (Exception ex) { ShowError(ex); }
    }
    private void EndEdit() => EndEdit(Selected?.Id);
    private void EndEdit(string? id)
    {
        CancelPreview();
        _draft = null;
        ReloadList(id);
    }
    private void BeginPlacement()
    {
        if (_draft is null && Selected is { } camera) Edit(camera, false);
        if (_draft is null || !FinishName()) return;
        _canvas.Placing = true;
        _canvas.SelectSpot(null);
        _canvas.Focus();
    }

    private void OpenSpot(string id)
    {
        if (_draft is null && Selected is { } camera) Edit(camera, false);
        if (_draft is null || (_canvas.SelectedId != id && !FinishName())) return;
        if (_canvas.Spots.FirstOrDefault(s => s.Id == id) is { } spot)
            _canvas.OpenNameEditor(spot);
    }

    private void AddSpot(PointF point)
    {
        if (!_canvas.Placing || _draft is null || !FinishName()) return;
        var spot = new ParkingSpot(Guid.NewGuid().ToString("N"), "", point.X, point.Y);
        _canvas.AddSpot(spot);
        UpdateSpotPicker();
        _canvas.OpenNameEditor(spot);
    }

    private bool FinishName()
    {
        if (!_canvas.Naming) return true;
        int index = _canvas.Spots.FindIndex(s => s.Id == _canvas.SelectedId);
        if (index < 0) return false;
        string name = _canvas.EnteredName;
        if (name.Length == 0 || _canvas.Spots.Any(s => s.Id != _canvas.SelectedId && string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            _status.Text = name.Length == 0 ? L("Enter a spot name.", "نام جایگاه را وارد کنید.")
                : L("This spot name already exists.", "این نام جایگاه تکراری است.");
            _canvas.FocusName();
            UpdateCommands();
            return false;
        }
        _canvas.Spots[index] = _canvas.Spots[index] with { Name = name };
        _canvas.CloseNameEditor();
        UpdateSpotPicker();
        UpdateCommands();
        UpdateSampleStatus();
        return true;
    }

    private void CancelName()
    {
        var spot = _canvas.Spots.FirstOrDefault(s => s.Id == _canvas.SelectedId);
        _canvas.CloseNameEditor();
        if (spot is { Name.Length: 0 }) _canvas.RemoveSpot(spot);
        UpdateSpotPicker();
        _canvas.SelectSpot(null);
        UpdateSampleStatus();
        _canvas.Focus();
    }
    private void InvalidatePreview()
    {
        if (_loading || _draft is null) return;
        CancelPreview();
        DisplaySample(null);
        UpdateCommands();
    }
    private void CancelPreview()
    {
        _discovery?.Cancel();
        var pending = _preview;
        _preview = null;
        pending?.Cancel();
    }
    private async Task RefreshDraftAsync()
    {
        if (_draft is null || _preview is not null || _discovery is not null) return;
        using var request = new CancellationTokenSource();
        _preview = request;
        UpdateCommands();
        _status.Text = L("Receiving image…", "در حال دریافت تصویر…");
        try
        {
            var draft = ReadFields() with { Spots = [] };
            ParkingSample? sample;
            if (string.IsNullOrEmpty(draft.Model))
            {
                byte[]? frame = await TestCameraSourceAsync(request.Token);
                var now = DateTime.UtcNow;
                sample = frame == null ? null : new ParkingSample(now, now, "ok", [], [], frame);
            }
            else
            {
                var camera = _store.PreparePreview(draft);
                sample = await Task.Run(() => _sampler.PreviewAsync(camera, request.Token), request.Token);
            }
            if (request.IsCancellationRequested || IsDisposed) return;
            DisplaySample(sample);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { if (!IsDisposed && !request.IsCancellationRequested) ShowError(ex); }
        finally
        {
            if (ReferenceEquals(_preview, request)) _preview = null;
            if (!IsDisposed) UpdateCommands();
        }
    }
    private async Task DeleteSpotAsync()
    {
        var spot = _canvas.Spots.FirstOrDefault(s => s.Id == _canvas.SelectedId);
        if (spot is null) return;
        string displayName = _canvas.Naming ? _canvas.EnteredName : spot.Name;
        if (!await DeleteConfirmation.ConfirmAsync(this, displayName.Length > 0 ? displayName : L("New spot", "جایگاه جدید")) || IsDisposed) return;
        _canvas.CloseNameEditor();
        _canvas.RemoveSpot(spot);
        UpdateSpotPicker();
        _canvas.SelectSpot(null);
    }
    private async Task DeleteCameraAsync()
    {
        if (Selected is not { } camera) return;
        string text = $"{camera.Name}  ·  {camera.Spots.Length} {(camera.TargetType == ParkingTarget.Person ? L("spots", "جایگاه") : L("parking spots", "جای پارک"))}";
        if (!await DeleteConfirmation.ConfirmAsync(this, text) || IsDisposed) return;
        try { _store.Delete(camera.Id, camera.Revision); ReloadList(null); }
        catch (Exception ex) { ShowError(ex); }
    }
    private void ShowError(Exception ex)
    {
        _status.Tag = true;
        _status.Visible = true;
        _status.Text = ex switch
        {
            ParkingSettingsException { Code: "invalid_name" } => L("Enter a camera name.", "نام دوربین را وارد کنید."),
            ParkingSettingsException { Code: "invalid_source" } => L("Enter a valid source address.", "آدرس معتبر منبع را وارد کنید."),
            ParkingSettingsException { Code: "shared_camera_not_found" } => L("Select an existing camera.", "یک دوربین موجود انتخاب کنید."),
            ParkingSettingsException { Code: "model_unavailable" } => L("Select an installed detection model.", "یک مدل تشخیص نصب‌شده انتخاب کنید."),
            ParkingSettingsException { Code: "invalid_input_size" } => L("Select a supported input size.", "یک اندازهٔ ورودی معتبر انتخاب کنید."),
            ParkingSettingsException { Code: "parking_conflict" or "camera_not_found" } => L("Camera settings changed. Reopen the editor.", "تنظیمات دوربین تغییر کرده است. ویرایش را دوباره باز کنید."),
            IOException or UnauthorizedAccessException => L("Unable to access parking settings.", "دسترسی به تنظیمات پارکینگ ممکن نیست."),
            _ => L("Check the camera and parking spot settings.", "تنظیمات دوربین و جایگاه‌ها را بررسی کنید.")
        };
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            VisibleChanged -= MonitoringVisibilityChanged;
            Resize -= MonitoringVisibilityChanged;
            EnabledChanged -= MonitoringVisibilityChanged;
            if (_monitorOwner is not null)
            {
                _monitorOwner.Resize -= MonitoringVisibilityChanged;
                _monitorOwner.VisibleChanged -= MonitoringVisibilityChanged;
            }
            StopLive();
            CancelPreview();
            _poll.Dispose();
            _bold.Dispose();
            _cameraIcon.Dispose();
        }
        base.Dispose(disposing);
    }
}
