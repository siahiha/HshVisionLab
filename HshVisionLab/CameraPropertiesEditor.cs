using System.Globalization;
using HshDetectionEngin.Capture;

namespace HshVisionLab;

internal sealed class CameraPropertiesEditor : UserControl
{
    private readonly Func<string, string, IFrameSource?>? _findRunningSource;
    private readonly Func<CameraRuntime[]>? _sharedCameras;
    private readonly Func<CancellationToken, Task<byte[]?>>? _parkingTest;
    private readonly Func<string, string, CancellationToken, Task<byte[]?>?>? _testActiveParkingCamera;
    private readonly TextBox _name = new(), _code = new(), _txtSource = Address(), _snapshot = Address();
    private readonly CheckBox _enabled = new() { AutoSize = true };
    private readonly NumericUpDown _reconnect = new() { Minimum = 1, Maximum = 120, Value = 3 };
    private readonly ComboBox _sourceKind = Choice(), _usbDevices = Choice(), _cmbTransport = Choice(), _shared = Choice();
    private readonly Button _findOnvif = MakeButton("Find cameras (ONVIF)", Color.SteelBlue);
    private readonly Button _refreshUsb = MakeButton("Refresh", Color.DimGray);
    private readonly Button _testSource = MakeButton("Test image", Color.SteelBlue);
    private readonly Label _sourceStatus = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly PictureBox _testImage = new() { Height = 160, SizeMode = PictureBoxSizeMode.Zoom, Visible = false };
    private readonly CancellationTokenSource _sourceLifetime = new();
    private CancellationTokenSource? _testRequest;
    private readonly TableLayoutPanel _sourceTable = new() { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
    private Control _networkRow = null!, _usbRow = null!, _previewRow = null!;
    private string? _legacySource;
    private int _revision;
    private bool _loading;
    private bool _usbLoaded;
    private sealed record Item(string Id, string Name) { public override string ToString() => Name; }
    internal event Action? SourceChanged;

    private sealed record UsbChoice(string Value, string Name, UsbCameraDevice? Device)
    {
        public override string ToString() => Name;
    }

    private bool IsUsbSelected => Kind == "usb";
    internal string Kind => (_sourceKind.SelectedItem as Item)?.Id ?? "rtsp";
    internal string SelectedSource => Kind switch
    {
        "usb" => (_usbDevices.SelectedItem as UsbChoice)?.Value ?? "",
        "shared" => (_shared.SelectedItem as Item)?.Id ?? "",
        "snapshot" => _snapshot.Text.Trim(),
        "legacy" => _legacySource ?? "",
        _ => _txtSource.Text.Trim()
    };
    private string Transport => _cmbTransport.SelectedItem?.ToString() ?? "TCP";

    internal static string SourceLabel(string source) => UiLocalization.T(
        CameraSourceSetup.IsUsbSource(source) ? "USB camera" :
        source.StartsWith("rtsp:", StringComparison.OrdinalIgnoreCase) || source.StartsWith("rtsps:", StringComparison.OrdinalIgnoreCase)
            ? "Network camera" : "Camera source");

    internal CameraPropertiesEditor(Func<string, string, IFrameSource?>? findRunningSource = null,
        Func<CameraRuntime[]>? sharedCameras = null, Func<CancellationToken, Task<byte[]?>>? parkingTest = null,
        Func<string, string, CancellationToken, Task<byte[]?>?>? testActiveParkingCamera = null)
    {
        _findRunningSource = findRunningSource;
        _sharedCameras = sharedCameras;
        _parkingTest = parkingTest;
        _testActiveParkingCamera = testActiveParkingCamera;
        Dock = DockStyle.Fill;
        AutoScroll = true;
        Controls.Add(_sourceTable);
        _sourceTable.ColumnStyles.Add(new(SizeType.AutoSize));
        _sourceTable.ColumnStyles.Add(new(SizeType.Percent, 100));
        AddRow("Camera name", _name);
        AddRow("Camera code", _code);
        AddRow("Enable camera", _enabled);
        AddRow("Source type", _sourceKind);
        _sourceKind.Items.Add(new Item("rtsp", UiLocalization.T("Network camera")));
        _sourceKind.Items.Add(new Item("usb", UiLocalization.T("USB camera")));
        if (sharedCameras != null)
        {
            _sourceKind.Items.Add(new Item("shared", UiLocalization.T("Existing camera")));
            _sourceKind.Items.Add(new Item("snapshot", UiLocalization.T("Snapshot")));
        }
        _networkRow = SourceAndAction(_txtSource, _findOnvif);
        AddRow("RTSP address", _networkRow);
        _usbRow = SourceAndAction(_usbDevices, _refreshUsb);
        AddRow("USB camera", _usbRow);
        AddRow("Existing camera", _shared);
        AddRow("Snapshot address", _snapshot);
        _cmbTransport.Items.AddRange(["TCP", "UDP"]);
        AddRow("RTSP transport", _cmbTransport);
        AddRow("Reconnect delay (seconds)", _reconnect);

        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        actions.Controls.Add(_testSource);
        actions.Controls.Add(_sourceStatus);
        var preview = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Dock = DockStyle.Top };
        _previewRow = preview;
        preview.Controls.Add(actions, 0, 0);
        _testImage.Dock = DockStyle.Top;
        preview.Controls.Add(_testImage, 0, 1);
        _sourceTable.Controls.Add(preview, 1, _sourceTable.RowCount++);

        _sourceKind.SelectedIndexChanged += (_, _) =>
        {
            SetSourceRowVisible(_networkRow, Kind == "rtsp");
            SetSourceRowVisible(_cmbTransport, Kind == "rtsp");
            SetSourceRowVisible(_usbRow, IsUsbSelected);
            SetSourceRowVisible(_snapshot, Kind == "snapshot");
            SetSourceRowVisible(_shared, Kind == "shared");
            _previewRow.Visible = Kind != "legacy";
            ResetSourcePreview();
            if (!_loading && !_usbLoaded && IsUsbSelected && Visible && IsHandleCreated) _ = RefreshUsbDevicesAsync();
        };
        VisibleChanged += (_, _) =>
        {
            if (!Visible)
            {
                if (_testRequest != null) { _testRequest.Cancel(); _sourceStatus.Text = ""; }
                return;
            }
            if (IsHandleCreated && IsUsbSelected && !_usbLoaded) _ = RefreshUsbDevicesAsync();
        };
        _snapshot.TextChanged += (_, _) => ResetSourcePreview();
        _shared.SelectedIndexChanged += (_, _) => ResetSourcePreview();
        _txtSource.TextChanged += (_, _) => ResetSourcePreview();
        _usbDevices.SelectedIndexChanged += (_, _) => ResetSourcePreview();
        _cmbTransport.SelectedIndexChanged += (_, _) => ResetSourcePreview();
        _refreshUsb.Click += async (_, _) => await RefreshUsbDevicesAsync();
        _findOnvif.Click += (_, _) =>
        {
            using var picker = new OnvifCameraForm();
            if (picker.ShowDialog(this) == DialogResult.OK) _txtSource.Text = picker.SourceUrl;
        };
        _testSource.Click += async (_, _) => await TestSourceAsync();
    }

    private static ComboBox Choice() => new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private static TextBox Address() => new() { RightToLeft = RightToLeft.No, UseSystemPasswordChar = true };
    private static Button MakeButton(string text, Color color) => new()
    {
        Text = UiLocalization.T(text), AutoSize = true, MinimumSize = new Size(70, 28),
        FlatStyle = FlatStyle.Flat, BackColor = color, ForeColor = Color.White
    };
    private void AddRow(string caption, Control input)
    {
        var label = new Label { Text = UiLocalization.T(caption), AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(0, 7, 10, 7) };
        input.Margin = new Padding(2, 4, 2, 4);
        input.AccessibleName = label.Text;
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        int row = _sourceTable.RowCount++;
        _sourceTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _sourceTable.Controls.Add(label, 0, row);
        _sourceTable.Controls.Add(input, 1, row);
    }

    private static TableLayoutPanel SourceAndAction(Control input, Button button)
    {
        var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, AutoSize = true };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        row.Controls.Add(input, 0, 0);
        row.Controls.Add(button, 1, 0);
        return row;
    }

    private void SetSourceRowVisible(Control control, bool visible)
    {
        int row = _sourceTable.GetRow(control);
        _sourceTable.Controls.Cast<Control>().First(label =>
            _sourceTable.GetColumn(label) == 0 && _sourceTable.GetRow(label) == row).Visible = visible;
        control.Visible = visible;
    }

    internal void LoadCamera(CameraSettings settings) =>
        LoadValues(settings.Name, settings.CameraCode, settings.Enabled, settings.ReconnectDelaySec,
            CameraSourceSetup.IsUsbSource(settings.SourceUrl) ? "usb" :
            string.IsNullOrEmpty(settings.SourceUrl) || CameraSourceSetup.IsTestableSource(settings.SourceUrl) ? "rtsp" : "legacy",
            settings.SourceUrl, settings.Transport);

    internal void LoadParking(ParkingCamera settings, bool isNew)
    {
        var cameras = _sharedCameras!.Invoke();
        _shared.Items.Clear();
        foreach (var camera in cameras) _shared.Items.Add(new Item(camera.Settings.Id, camera.Settings.Name));
        string kind = isNew ? "rtsp" : settings.SourceKind;
        LoadValues(settings.Name, settings.CameraCode, settings.Enabled, settings.ReconnectDelaySec,
            kind, kind == "shared" ? settings.SharedCameraId : settings.SourceUrl, settings.Transport);
    }

    private void LoadValues(string name, string code, bool enabled, int reconnect, string kind, string? source, string transport)
    {
        _loading = true;
        _revision++;
        _usbLoaded = false;
        _refreshUsb.Enabled = true;
        _name.Text = name;
        _code.Text = code;
        _enabled.Checked = enabled;
        _reconnect.Value = Math.Clamp(reconnect, 1, 120);
        _cmbTransport.SelectedItem = transport.ToUpperInvariant() == "UDP" ? "UDP" : "TCP";
        _snapshot.Text = kind == "snapshot" ? source ?? "" : "";
        _txtSource.Text = kind == "rtsp" ? source ?? "" : "";
        _shared.SelectedItem = _shared.Items.Cast<Item>().FirstOrDefault(i => kind == "shared" && i.Id == source);
        _usbDevices.Items.Clear();
        _legacySource = kind == "legacy" ? source : null;
        if (kind == "legacy")
        {
            _sourceKind.Items.Add(new Item(kind, UiLocalization.T("Previously configured source")));
        }
        if (kind == "usb" && !string.IsNullOrEmpty(source))
        {
            _usbDevices.Items.Add(new UsbChoice(source, UiLocalization.T("Configured USB camera"), null));
            _usbDevices.SelectedIndex = 0;
        }
        _sourceKind.SelectedItem = _sourceKind.Items.Cast<Item>().First(i => i.Id == kind);
        _loading = false;
        ResetSourcePreview();
        if (IsUsbSelected && Visible && IsHandleCreated) _ = RefreshUsbDevicesAsync();
    }

    internal void ApplyTo(CameraSettings camera)
    {
        camera.Name = _name.Text.Trim();
        camera.CameraCode = _code.Text.Trim();
        camera.Enabled = _enabled.Checked;
        camera.ReconnectDelaySec = (int)_reconnect.Value;
        camera.SourceUrl = SelectedSource;
        camera.Transport = Transport;
    }

    internal ParkingCamera ApplyTo(ParkingCamera camera) => camera with
    {
        Name = _name.Text.Trim(), CameraCode = _code.Text.Trim(), Enabled = _enabled.Checked,
        ReconnectDelaySec = (int)_reconnect.Value, SourceKind = Kind,
        SharedCameraId = Kind == "shared" ? SelectedSource : null,
        SourceUrl = Kind == "shared" ? null : SelectedSource, Transport = Transport.ToLowerInvariant()
    };

    internal string? ValidationError() => string.IsNullOrWhiteSpace(_name.Text) ? UiLocalization.T("Camera name is required.") :
        Kind == "legacy" || CanTestSource() ? null : UiLocalization.T(Kind switch
        {
            "usb" => "Select a USB camera.", "shared" => "Select an existing camera.",
            "snapshot" => "Enter a valid snapshot address.", _ => "Enter a valid RTSP address."
        });

    private async Task RefreshUsbDevicesAsync()
    {
        if (!_refreshUsb.Enabled) return;
        int revision = _revision;
        _refreshUsb.Enabled = false;
        var previous = _usbDevices.SelectedItem as UsbChoice;
        var token = _sourceLifetime.Token;
        try
        {
            var devices = await Task.Run(CameraSourceSetup.ListUsbDevices, token);
            if (token.IsCancellationRequested || revision != _revision || !IsUsbSelected) return;
            _loading = true;
            _usbDevices.Items.Clear();
            UsbChoice? selected = null;
            foreach (var device in devices)
            {
                bool matches = previous != null && (previous.Value == device.Id ||
                    int.TryParse(previous.Value, out int index) && index == device.Index);
                var choice = new UsbChoice(matches ? previous!.Value : device.Id, device.Name, device);
                _usbDevices.Items.Add(choice);
                if (matches) selected = choice;
            }
            if (previous != null && selected == null)
            {
                selected = previous with { Name = UiLocalization.T("Configured USB camera (unavailable)"), Device = null };
                _usbDevices.Items.Add(selected);
            }
            _usbDevices.SelectedItem = selected ?? (_usbDevices.Items.Count == 1 ? _usbDevices.Items[0] : null);
            _loading = false;
            _usbLoaded = true;
            if (previous?.Value != (_usbDevices.SelectedItem as UsbChoice)?.Value) ResetSourcePreview();
            if (devices.Count == 0) _sourceStatus.Text = UiLocalization.T("No USB cameras found.");
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            if (IsUsbSelected && revision == _revision) _sourceStatus.Text = UiLocalization.T("Unable to list USB cameras.");
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        finally
        {
            if (!token.IsCancellationRequested && revision == _revision) { _loading = false; _refreshUsb.Enabled = true; }
        }
    }

    private bool CanTestSource() => Kind switch
    {
        "shared" => _shared.SelectedItem != null,
        "snapshot" => Uri.TryCreate(SelectedSource, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0,
        "legacy" => false,
        _ => CameraSourceSetup.IsTestableSource(SelectedSource) && CameraSourceSetup.IsUsbSource(SelectedSource) == IsUsbSelected
    };

    private void ResetSourcePreview()
    {
        if (_loading) return;
        _testRequest?.Cancel();
        _sourceStatus.Text = "";
        var old = _testImage.Image;
        _testImage.Image = null;
        old?.Dispose();
        _testImage.Visible = false;
        _testSource.Enabled = CanTestSource();
        SourceChanged?.Invoke();
    }

    private async Task TestSourceAsync()
    {
        if (!CanTestSource()) return;
        _testRequest?.Cancel();
        var old = _testImage.Image;
        _testImage.Image = null;
        old?.Dispose();
        _testImage.Visible = false;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_sourceLifetime.Token);
        _testRequest = request;
        _testSource.Enabled = false;
        _sourceStatus.Text = UiLocalization.T("Reading camera image…");
        try
        {
            string source = SelectedSource;
            string transport = Transport;
            IFrameSource? active = _findRunningSource?.Invoke(source, transport);
            if (active == null && IsUsbSelected && _usbDevices.SelectedItem is UsbChoice { Device: { } device })
                active = _findRunningSource?.Invoke(source == device.Id ? device.Index.ToString(CultureInfo.InvariantCulture) : device.Id, transport);
            byte[]? jpeg;
            if (_parkingTest != null) jpeg = await _parkingTest(request.Token);
            else
            {
                jpeg = await Task.Run(async () =>
                {
                    var parked = active == null ? _testActiveParkingCamera?.Invoke(source, transport, request.Token) : null;
                    return parked != null ? await parked : await CameraSourceSetup.TestAsync(source, transport, active, request.Token);
                }, request.Token);
            }
            if (request.IsCancellationRequested) return;
            if (jpeg == null) throw new IOException();
            using var stream = new MemoryStream(jpeg, writable: false);
            using var image = Image.FromStream(stream);
            _testImage.Image = new Bitmap(image);
            _testImage.Visible = true;
            _sourceStatus.Text = "";
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (CameraSourceTestBusyException) { _sourceStatus.Text = UiLocalization.T("Another camera image test is running."); }
        catch (TimeoutException) { _sourceStatus.Text = UiLocalization.T("Camera image timed out."); }
        catch (Exception) { _sourceStatus.Text = UiLocalization.T("Unable to read a camera image."); }
        finally
        {
            if (ReferenceEquals(_testRequest, request))
            {
                _testRequest = null;
                if (!IsDisposed && !_sourceLifetime.IsCancellationRequested) _testSource.Enabled = CanTestSource();
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_sourceLifetime.IsCancellationRequested)
        {
            _sourceLifetime.Cancel();
            _sourceLifetime.Dispose();
            _testImage.Image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
