using System.Runtime.InteropServices;
using PuntoVoice.App.Services;
using PuntoVoice.Core;
using PuntoVoice.Infrastructure.Speech;

namespace PuntoVoice.App;

internal sealed class SettingsForm : Form
{
    private readonly float _scale;
    private readonly AppSettings _original;
    private readonly ComboBox _modelCombo;
    private readonly ComboBox _injectionCombo;
    private readonly ComboBox _microphoneCombo;
    private readonly CheckBox _trailingSpaceCheck;
    private readonly CheckBox _overlayCheck;
    private readonly CheckBox _startupCheck;
    private readonly CheckBox _gpuCheck;
    private readonly CheckBox _textPolishCheck;
    private readonly Icon _icon;

    public SettingsForm(
        AppSettings settings,
        IReadOnlyList<AudioDeviceInfo> devices,
        IReadOnlyList<WhisperModelDescriptor> models)
    {
        _original = (settings ?? throw new ArgumentNullException(nameof(settings))).Normalize();
        _scale = DetectScale();

        Text = "PuntoVoice — настройки";
        _icon = AppIcons.Load();
        Icon = _icon;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.FromArgb(248, 249, 252);
        ClientSize = new Size(S(700f), S(548f));
        Font = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 13,
            Padding = new Padding(S(22f), S(18f), S(22f), S(18f))
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(230f)));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

        for (int row = 0; row < 11; row++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var introLabel = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = S(84f),
            ForeColor = Color.FromArgb(68, 72, 84),
            Text = "Удерживайте Shift+Space в любом приложении, говорите и отпустите клавиши — " +
                   "распознанный текст вставится в позицию курсора. Язык берётся из текущей раскладки клавиатуры (RU / EN). " +
                   "Короткое нажатие Shift+Space (до 250 мс) работает как обычный пробел, поэтому привычный набор текста не ломается."
        };
        layout.Controls.Add(introLabel, 0, 0);
        layout.SetColumnSpan(introLabel, 2);

        layout.Controls.Add(CreateLabel("Модель распознавания:"), 0, 1);
        _modelCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            Margin = new Padding(S(3f), S(2f), S(3f), S(2f))
        };
        foreach (WhisperModelDescriptor model in models)
        {
            _modelCombo.Items.Add(new ModelItem(model));
        }

        SelectModel(models);
        layout.Controls.Add(_modelCombo, 1, 1);

        var modelHint = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = S(48f),
            Font = new Font("Segoe UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point),
            ForeColor = Color.FromArgb(105, 110, 124),
            Text = "Base — лучший выбор для начала. Small точнее для русского, но заметно медленнее. " +
                   "Модель хранится локально и работает офлайн; новая модель скачается один раз при выборе."
        };
        layout.Controls.Add(modelHint, 0, 2);
        layout.SetColumnSpan(modelHint, 2);

        layout.Controls.Add(CreateLabel("Способ вставки:"), 0, 3);
        _injectionCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            Margin = new Padding(S(3f), S(2f), S(3f), S(2f))
        };
        _injectionCombo.Items.Add(new InjectionItem(
            InjectionMode.UnicodeTyping,
            "Unicode-ввод (рекомендуется)"));
        _injectionCombo.Items.Add(new InjectionItem(
            InjectionMode.ClipboardPaste,
            "Через буфер обмена (Ctrl+V)"));
        SelectInjectionMode();
        layout.Controls.Add(_injectionCombo, 1, 3);

        var injectionHint = new Label
        {
            AutoSize = false,
            Dock = DockStyle.Fill,
            Height = S(30f),
            Font = new Font("Segoe UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point),
            ForeColor = Color.FromArgb(105, 110, 124),
            Text = "Unicode-ввод не изменяет буфер обмена. Режим Ctrl+V полезен, если приложение не принимает посимвольный ввод."
        };
        layout.Controls.Add(injectionHint, 0, 4);
        layout.SetColumnSpan(injectionHint, 2);

        layout.Controls.Add(CreateLabel("Микрофон:"), 0, 5);
        _microphoneCombo = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Dock = DockStyle.Fill,
            Margin = new Padding(S(3f), S(2f), S(3f), S(2f))
        };
        _microphoneCombo.Items.Add(new DeviceItem(-1, "По умолчанию (системный)"));
        foreach (AudioDeviceInfo device in devices)
        {
            _microphoneCombo.Items.Add(new DeviceItem(device.Number, device.Name));
        }

        SelectMicrophone();
        layout.Controls.Add(_microphoneCombo, 1, 5);

        _trailingSpaceCheck = new CheckBox
        {
            AutoSize = true,
            Checked = _original.AppendTrailingSpace,
            Margin = new Padding(S(3f), S(10f), S(3f), S(2f)),
            Text = "Добавлять пробел в конце вставленного текста"
        };
        layout.Controls.Add(_trailingSpaceCheck, 0, 6);
        layout.SetColumnSpan(_trailingSpaceCheck, 2);

        _overlayCheck = new CheckBox
        {
            AutoSize = true,
            Checked = _original.ShowOverlay,
            Margin = new Padding(S(3f), S(4f), S(3f), S(2f)),
            Text = "Показывать индикатор записи и распознавания"
        };
        layout.Controls.Add(_overlayCheck, 0, 7);
        layout.SetColumnSpan(_overlayCheck, 2);

        _startupCheck = new CheckBox
        {
            AutoSize = true,
            Checked = _original.LaunchAtStartup,
            Margin = new Padding(S(3f), S(4f), S(3f), S(2f)),
            Text = "Запускать PuntoVoice при входе в Windows"
        };
        layout.Controls.Add(_startupCheck, 0, 8);
        layout.SetColumnSpan(_startupCheck, 2);

        _gpuCheck = new CheckBox
        {
            AutoSize = true,
            Checked = _original.UseGpu,
            Margin = new Padding(S(3f), S(4f), S(3f), S(2f)),
            Text = "Использовать GPU (Vulkan), если доступен (при смене перезапустите приложение)"
        };
        layout.Controls.Add(_gpuCheck, 0, 9);
        layout.SetColumnSpan(_gpuCheck, 2);

        _textPolishCheck = new CheckBox
        {
            AutoSize = true,
            Checked = _original.UseTextPostProcessing,
            Margin = new Padding(S(3f), S(4f), S(3f), S(2f)),
            Text = "Улучшать текст с помощью ИИ (GPU; модель ~1 ГБ на язык скачается при первом использовании)"
        };
        layout.Controls.Add(_textPolishCheck, 0, 10);
        layout.SetColumnSpan(_textPolishCheck, 2);

        var saveButton = new Button
        {
            AutoSize = false,
            BackColor = Color.FromArgb(92, 84, 245),
            FlatStyle = FlatStyle.Flat,
            ForeColor = Color.White,
            Margin = new Padding(S(8f), 0, 0, 0),
            Size = new Size(S(118f), S(34f)),
            Text = "Сохранить",
            UseVisualStyleBackColor = false
        };
        saveButton.FlatAppearance.BorderSize = 0;
        saveButton.Click += OnSaveClicked;

        var cancelButton = new Button
        {
            AutoSize = false,
            DialogResult = DialogResult.Cancel,
            Margin = new Padding(0, 0, 0, 0),
            Size = new Size(S(104f), S(34f)),
            Text = "Отмена"
        };

        var buttonsPanel = new FlowLayoutPanel
        {
            AutoSize = true,
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            Margin = new Padding(0, S(12f), 0, 0),
            WrapContents = false
        };
        buttonsPanel.Controls.Add(saveButton);
        buttonsPanel.Controls.Add(cancelButton);

        layout.Controls.Add(buttonsPanel, 0, 12);
        layout.SetColumnSpan(buttonsPanel, 2);

        Controls.Add(layout);
        AcceptButton = saveButton;
        CancelButton = cancelButton;
        Shown += (_, _) =>
        {
            Activate();
            BringToFront();
        };
    }

    public AppSettings? Result { get; private set; }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _icon.Dispose();
        }

        base.Dispose(disposing);
    }

    private static float DetectScale()
    {
        try
        {
            uint dpi = GetDpiForSystem();
            if (dpi >= 96)
            {
                return dpi / 96f;
            }
        }
        catch
        {
        }

        try
        {
            using Graphics graphics = Graphics.FromHwnd(IntPtr.Zero);
            return Math.Max(1f, graphics.DpiX / 96f);
        }
        catch
        {
            return 1f;
        }
    }

    private Label CreateLabel(string text) => new()
    {
        AutoSize = true,
        ForeColor = Color.FromArgb(36, 38, 46),
        Margin = new Padding(S(3f), S(6f), S(3f), S(2f)),
        Text = text
    };

    private int S(float logicalPixels) => (int)MathF.Round(logicalPixels * _scale);

    private void SelectModel(IReadOnlyList<WhisperModelDescriptor> models)
    {
        for (int index = 0; index < _modelCombo.Items.Count; index++)
        {
            if (_modelCombo.Items[index] is ModelItem item
                && string.Equals(item.Descriptor.Id, _original.ModelId, StringComparison.OrdinalIgnoreCase))
            {
                _modelCombo.SelectedIndex = index;
                return;
            }
        }

        if (_modelCombo.Items.Count > 0)
        {
            _modelCombo.SelectedIndex = 0;
        }
    }

    private void SelectInjectionMode()
    {
        for (int index = 0; index < _injectionCombo.Items.Count; index++)
        {
            if (_injectionCombo.Items[index] is InjectionItem item && item.Mode == _original.InjectionMode)
            {
                _injectionCombo.SelectedIndex = index;
                return;
            }
        }

        _injectionCombo.SelectedIndex = 0;
    }

    private void SelectMicrophone()
    {
        for (int index = 0; index < _microphoneCombo.Items.Count; index++)
        {
            if (_microphoneCombo.Items[index] is DeviceItem item && item.Number == _original.InputDeviceNumber)
            {
                _microphoneCombo.SelectedIndex = index;
                return;
            }
        }

        _microphoneCombo.SelectedIndex = 0;
    }

    private void OnSaveClicked(object? sender, EventArgs e)
    {
        if (_modelCombo.SelectedItem is not ModelItem model
            || _injectionCombo.SelectedItem is not InjectionItem injection
            || _microphoneCombo.SelectedItem is not DeviceItem device)
        {
            return;
        }

        Result = (_original with
        {
            ModelId = model.Descriptor.Id,
            InjectionMode = injection.Mode,
            InputDeviceNumber = device.Number,
            AppendTrailingSpace = _trailingSpaceCheck.Checked,
            ShowOverlay = _overlayCheck.Checked,
            LaunchAtStartup = _startupCheck.Checked,
            UseGpu = _gpuCheck.Checked,
            UseTextPostProcessing = _textPolishCheck.Checked
        }).Normalize();

        DialogResult = DialogResult.OK;
        Close();
    }

    private sealed class ModelItem
    {
        public ModelItem(WhisperModelDescriptor descriptor)
        {
            Descriptor = descriptor;
        }

        public WhisperModelDescriptor Descriptor { get; }

        public override string ToString() => $"{Descriptor.DisplayName} ({Descriptor.ApproximateSize})";
    }

    private sealed class InjectionItem
    {
        public InjectionItem(InjectionMode mode, string text)
        {
            Mode = mode;
            Text = text;
        }

        public InjectionMode Mode { get; }

        public string Text { get; }

        public override string ToString() => Text;
    }

    private sealed class DeviceItem
    {
        public DeviceItem(int number, string name)
        {
            Number = number;
            Name = name;
        }

        public int Number { get; }

        public string Name { get; }

        public override string ToString() => Name;
    }
}
