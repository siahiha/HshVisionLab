using HshDetectionEngin.Capture;

namespace HshVisionLab;

internal sealed class OnvifCameraForm : Form
{
    private readonly CameraOnvifClient _client = new();
    private readonly ComboBox _devices = Picker(), _profiles = Picker();
    private readonly TextBox _username = new(), _password = new() { UseSystemPasswordChar = true };
    private readonly Button _discover = Command("Find cameras"), _load = Command("Get profiles"), _choose = Command("Select");
    private readonly Label _status = new() { AutoSize = true, Dock = DockStyle.Top };
    private CancellationTokenSource? _pending;
    internal string SourceUrl { get; private set; } = "";

    internal OnvifCameraForm()
    {
        Text = "Find cameras (ONVIF)";
        Size = new Size(550, 385);
        MinimumSize = new Size(420, 345);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;
        var fields = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Field("Camera", _devices);
        Field("Username", _username);
        Field("Password", _password);
        var requests = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Top };
        requests.Controls.AddRange([_discover, _load]);
        fields.Controls.Add(requests, 1, fields.RowCount++);
        Field("Stream profile", _profiles);
        fields.Controls.Add(_status, 1, fields.RowCount++);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        scroll.Controls.Add(fields);
        var footer = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(8), Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft };
        var cancel = Command("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        footer.Controls.AddRange([_choose, cancel]);
        Controls.Add(scroll);
        Controls.Add(footer);
        CancelButton = cancel;
        _devices.DisplayMember = nameof(DeviceItem.Label);
        _profiles.DisplayMember = nameof(OnvifCameraProfile.Name);
        _devices.SelectedIndexChanged += (_, _) =>
        {
            _username.Clear();
            _password.Clear();
            InvalidateProfiles();
        };
        _username.TextChanged += (_, _) => InvalidateProfiles();
        _password.TextChanged += (_, _) => InvalidateProfiles();
        _profiles.SelectedIndexChanged += (_, _) => UpdateButtons();
        _discover.Click += async (_, _) => await QueryAsync(discover: true);
        _load.Click += async (_, _) => await QueryAsync(discover: false);
        _choose.Click += (_, _) =>
        {
            if (_profiles.SelectedItem is OnvifCameraProfile profile)
            {
                SourceUrl = profile.SourceUrl;
                DialogResult = DialogResult.OK;
            }
        };
        UiLocalization.Apply(this);
        UpdateButtons();
        Shown += async (_, _) => await QueryAsync(discover: true);

        void Field(string label, Control control)
        {
            int row = fields.RowCount++;
            fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 8, 8) }, 0, row);
            control.Dock = DockStyle.Fill;
            control.Margin = new Padding(3, 6, 3, 6);
            fields.Controls.Add(control, 1, row);
        }
    }

    private sealed record DeviceItem(OnvifCameraDevice Device)
    {
        public string Label => Device.Name == Device.Host ? Device.Host : $"{Device.Name} ({Device.Host})";
    }

    private static ComboBox Picker() => new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private static Button Command(string text) => new() { Text = text, AutoSize = true, MinimumSize = new Size(80, 29) };

    private void InvalidateProfiles()
    {
        _profiles.Items.Clear();
        _status.Text = "";
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        bool ready = _pending == null;
        _discover.Enabled = _devices.Enabled = _username.Enabled = _password.Enabled = ready;
        _load.Enabled = ready && _devices.SelectedIndex >= 0;
        _choose.Enabled = ready && _profiles.SelectedIndex >= 0;
    }

    private async Task QueryAsync(bool discover)
    {
        if (_pending != null) return;
        using var request = new CancellationTokenSource();
        _pending = request;
        InvalidateProfiles();
        if (discover) _devices.Items.Clear();
        _status.Text = UiLocalization.T(discover ? "Finding cameras…" : "Reading profiles…");
        try
        {
            if (discover)
            {
                var devices = await _client.DiscoverAsync(request.Token);
                if (request.IsCancellationRequested) return;
                foreach (var device in devices) _devices.Items.Add(new DeviceItem(device));
                if (_devices.Items.Count > 0) _devices.SelectedIndex = 0;
                _status.Text = devices.Count == 0 ? UiLocalization.T("No ONVIF cameras found.") : "";
            }
            else if (_devices.SelectedItem is DeviceItem selected)
            {
                var profiles = await _client.GetProfilesAsync(selected.Device.Id, _username.Text, _password.Text, request.Token);
                if (request.IsCancellationRequested) return;
                foreach (var profile in profiles) _profiles.Items.Add(profile);
                if (_profiles.Items.Count > 0) _profiles.SelectedIndex = 0;
                _status.Text = profiles.Count == 0 ? UiLocalization.T("No RTSP profiles found.") : "";
            }
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (OnvifCameraException ex)
        {
            _status.Text = UiLocalization.T(ex.Code switch
            {
                "onvif_device_expired" => "Find the camera again.",
                "onvif_auth" => "Check the camera username and password.",
                "onvif_timeout" => "The ONVIF request timed out.",
                _ => "Unable to contact the ONVIF device."
            });
        }
        catch (Exception) { _status.Text = UiLocalization.T("Unable to contact the ONVIF device."); }
        finally
        {
            _pending = null;
            if (!IsDisposed && !request.IsCancellationRequested) UpdateButtons();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _pending?.Cancel();
        base.Dispose(disposing);
    }
}
