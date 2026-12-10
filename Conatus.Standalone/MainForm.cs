using System.Diagnostics;
using System.Globalization;
using Conatus.Dsp.Shared;
using Conatus.Dsp.Voices;
using Conatus.Engine;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;
using Conatus.Engine.Presets;
using Conatus.Engine.Recording;
using Conatus.Engine.Scales;
using Conatus.Standalone.Audio;
using Conatus.Standalone.Developer;
using Conatus.Standalone.Dialogs;
using Conatus.Standalone.Input;
using Conatus.Ui;

namespace Conatus.Standalone;

/// <summary>
/// The instrument's window, and the hub of the standalone: it owns the engine, the audio and
/// MIDI hosts and the preset library, and shows the developer panel as its whole client area
/// until the instrument's own panel takes that place. The menus hold what a plugin's host would
/// own - the devices, recording, the bounce - and what is neither a parameter nor part of a
/// patch: presets, the scale read from a file, the limiter.
///
/// <para>
/// A UI timer does for the engine what the audio thread cannot do itself - a roll of the
/// randomizer allocates, so the engine only asks for one - and keeps the controls, the meters
/// and the state of a recording up to date.
/// </para>
/// </summary>
internal sealed class MainForm : Form
{
    private const int PollIntervalMs = 33;
    private const int StatusEveryPolls = 6;
    private const int ToolbarEveryPolls = 3;
    private const int SmokeCloseMs = 2500;
    private const int NoticeMs = 8000;
    private const float MeterDecay = 0.85f;

    private static readonly Color RecordingRed = Color.FromArgb(200, 48, 48);

    private readonly LaunchOptions options;
    private readonly HostSettings settings = HostSettings.Load();
    private readonly ConatusEngine engine = new();
    private readonly AudioHost host;
    private readonly MidiHost midi;
    private readonly KeyboardMidi keyboard;
    private readonly PresetLibrary library = new();
    private readonly DeveloperPanel panel;
    private readonly Xoshiro128 seeds = new(((ulong)Environment.TickCount64 * 0x9E3779B97F4A7C15UL) ^ (ulong)DateTime.UtcNow.Ticks);
    private readonly System.Windows.Forms.Timer timer = new() { Interval = PollIntervalMs };

    private readonly MenuStrip menu = new();
    private readonly ToolStrip toolbar = new() { GripStyle = ToolStripGripStyle.Hidden };
    private readonly StatusStrip statusBar = new();
    private readonly ToolStripButton recordButton = new("● Rec");
    private readonly ToolStripLabel recordLabel = new("");
    private readonly ToolStripButton holdButton = new("Hold") { CheckOnClick = true, ToolTipText = "Hold the gate open, with or without a key (F6)" };
    private readonly ToolStripButton muteButton = new("Mute") { CheckOnClick = true, ToolTipText = "Mute the output (F7)" };
    private readonly ToolStripLabel seedLabel = new("");
    private readonly ToolStripStatusLabel statusLabel = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripStatusLabel loadLabel = new();
    private readonly ToolStripStatusLabel midiLabel = new();
    private readonly ToolStripProgressBar meterLeft = new() { AutoSize = false, Width = 70, Maximum = 1000, Style = ProgressBarStyle.Continuous };
    private readonly ToolStripProgressBar meterRight = new() { AutoSize = false, Width = 70, Maximum = 1000, Style = ProgressBarStyle.Continuous };
    private readonly ToolStripMenuItem recordItem = new("&Record") { ShortcutKeys = Keys.F9 };
    private readonly ToolStripMenuItem limiterItem = new("&Limiter") { CheckOnClick = true };
    private readonly ToolStripMenuItem keyboardItem = new("Computer &Keyboard Plays Notes") { CheckOnClick = true };
    private readonly ToolStripMenuItem midiMenu = new("&MIDI");
    private readonly ToolStripMenuItem presetMenu = new("&Presets");
    private readonly ToolStripMenuItem developMenu = new("&Develop");
    private readonly ToolStripMenuItem recordFormatMenu = new("Record &Format");

    private string? currentPresetPath;
    private string currentPresetName = "Init";
    private int presetListStart;
    private int polls;
    private float meterL;
    private float meterR;
    private long shownMidiMessages;
    private string? notice;
    private long noticeUntil;

    public MainForm(LaunchOptions options)
    {
        this.options = options;
        Text = "Conatus";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1000, 660);
        MinimumSize = new Size(700, 420);
        KeyPreview = true;

        engine.LimiterOn = settings.Limiter;
        host = new AudioHost(engine, settings);
        midi = new MidiHost(engine.Midi);
        keyboard = new KeyboardMidi(engine.Midi);
        panel = new DeveloperPanel(engine, midi, keyboard) { Dock = DockStyle.Fill };

        BuildMenu();
        BuildToolbar();
        BuildStatusBar();
        Controls.Add(panel);
        Controls.Add(toolbar);
        Controls.Add(statusBar);
        Controls.Add(menu);
        MainMenuStrip = menu;
        panel.BringToFront();
        timer.Tick += OnTick;
    }

    /// <summary>What the process ends with: 0, or 1 when the self-test found a row that does not work.</summary>
    public int ExitCode { get; private set; }

    // ---- The window's life ----

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);

        // Before the stream starts: the test moves every parameter to its ends and back.
        if (options.SelfTest)
        {
            var report = panel.SelfTest();
            Console.WriteLine(report);
            if (!report.StartsWith("0 failures", StringComparison.Ordinal))
                ExitCode = 1;
        }

        StartAudio();
        if (!midi.Open(settings.MidiDevice) && midi.Error is not null)
            Notice(midi.Error);

        if (options.PresetPath is not null)
        {
            var resolved = library.Find(options.PresetPath);
            if (resolved is null)
                Notice($"Preset '{options.PresetPath}' not found.");
            else
                LoadPreset(resolved);
        }

        timer.Start();
        if (!options.Smoke)
            return;

        // Every page is built and polled once, so a smoke run goes through all of the panel.
        for (var page = 0; page < panel.PageCount; page++)
        {
            panel.ShowPage(page);
            panel.Poll();
            if (options.ScreenshotFolder is { } folder)
                SaveScreenshot(folder, page);
        }

        // So are the menus that are filled as they open, a roll and the way back to the init patch.
        panel.ShowPage(0);
        FillMidiMenu();
        FillPresetList();
        CheckDevelopMenu();
        Randomize();
        NewPatch();
        var closer = new System.Windows.Forms.Timer { Interval = SmokeCloseMs };
        closer.Tick += (_, _) =>
        {
            closer.Stop();
            closer.Dispose();
            if (options.SelfTest)
                Console.WriteLine($"Audio : {host.Description}; {host.Callbacks} callbacks, last block {host.LastBlockFrames} frames, overruns {host.Overruns} (plus {host.StartupOverruns} at the start)");

            Close();
        };
        closer.Start();
    }

    private void SaveScreenshot(string folder, int page)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Refresh();
            using var bitmap = new Bitmap(Width, Height);
            DrawToBitmap(bitmap, new Rectangle(Point.Empty, Size));
            bitmap.Save(Path.Combine(folder, $"developer-page{page + 1}.png"), System.Drawing.Imaging.ImageFormat.Png);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException or ArgumentException)
        {
            Notice("Screenshot failed: " + ex.Message);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        timer.Stop();
        keyboard.ReleaseAll();
        host.StopRecording();
        host.Dispose();
        midi.Dispose();
        settings.Save();
        base.OnFormClosing(e);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        keyboard.ReleaseAll();
        base.OnDeactivate(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            timer.Dispose();

        base.Dispose(disposing);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (KeyboardMidiActive(e) && keyboard.KeyDown(e.KeyCode))
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (settings.KeyboardMidi && keyboard.KeyUp(e.KeyCode))
        {
            e.Handled = true;
            return;
        }

        base.OnKeyUp(e);
    }

    // The keys play notes unless a shortcut is meant or a box that takes text has the focus.
    private bool KeyboardMidiActive(KeyEventArgs e)
    {
        if (!settings.KeyboardMidi || e.Control || e.Alt)
            return false;

        var control = ActiveControl;
        while (control is ContainerControl container && container.ActiveControl is not null)
            control = container.ActiveControl;

        return control is not (TextBoxBase or NumericUpDown or ComboBox { DropDownStyle: not ComboBoxStyle.DropDownList });
    }

    // ---- Menus, toolbar, status bar ----

    private void BuildMenu()
    {
        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.Add(Item("&New (Init Patch)", Keys.Control | Keys.N, NewPatch));
        file.DropDownItems.Add(Item("&Open Preset…", Keys.Control | Keys.O, OpenPreset));
        file.DropDownItems.Add(Item("&Save Preset", Keys.Control | Keys.S, () => SavePreset(forceDialog: false)));
        file.DropDownItems.Add(Item("Save Preset &As…", Keys.Control | Keys.Shift | Keys.S, () => SavePreset(forceDialog: true)));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("Load Scala Sca&le (.scl)…", Keys.None, LoadScale));
        file.DropDownItems.Add(Item("&Clear User Scale", Keys.None, () =>
        {
            engine.UserScale = null;
            Notice("User scale cleared: the User entry of the scale list plays every semitone.");
        }));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("&Bounce to WAV…", Keys.Control | Keys.B, Bounce));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("E&xit", Keys.Alt | Keys.F4, Close));

        var audio = new ToolStripMenuItem("&Audio");
        audio.DropDownItems.Add(Item("Audio && MIDI &Settings…", Keys.Control | Keys.Oemcomma, ShowSettings));
        audio.DropDownItems.Add(Item("&Restart Audio", Keys.None, RestartAudio));
        audio.DropDownItems.Add(Item("Sto&p Audio", Keys.None, () =>
        {
            host.Stop();
            UpdateStatus();
        }));
        audio.DropDownItems.Add(new ToolStripSeparator());
        recordItem.Click += (_, _) => ToggleRecording();
        audio.DropDownItems.Add(recordItem);
        foreach (var format in new[] { WavSampleFormat.Pcm24, WavSampleFormat.Float32 })
        {
            var chosen = format;
            var item = new ToolStripMenuItem(FormatName(format)) { Checked = settings.RecordFormat == format };
            item.Click += (_, _) =>
            {
                settings.RecordFormat = chosen;
                CheckRecordFormat();
            };
            recordFormatMenu.DropDownItems.Add(item);
        }

        audio.DropDownItems.Add(recordFormatMenu);
        audio.DropDownItems.Add(Item("Open Recordings &Folder", Keys.None, () => OpenFolder(settings.EffectiveRecordFolder)));
        audio.DropDownItems.Add(new ToolStripSeparator());
        limiterItem.Checked = settings.Limiter;
        limiterItem.Click += (_, _) =>
        {
            settings.Limiter = limiterItem.Checked;
            engine.LimiterOn = settings.Limiter;
            settings.Save();
            Notice(settings.Limiter ? "Limiter on: nothing leaves above the ceiling." : "Limiter off: the output is as loud as the patch makes it.");
        };
        audio.DropDownItems.Add(limiterItem);
        audio.DropDownItems.Add(Item("ASIO &Control Panel…", Keys.None, () =>
        {
            if (host.CanShowAsioPanel)
                host.ShowAsioControlPanel();
            else
                Notice("The ASIO control panel is there while an ASIO driver is running.");
        }));

        keyboardItem.Click += (_, _) =>
        {
            settings.KeyboardMidi = keyboardItem.Checked;
            if (!settings.KeyboardMidi)
                keyboard.ReleaseAll();

            settings.Save();
        };
        midiMenu.DropDownOpening += (_, _) => FillMidiMenu();
        FillMidiMenu();

        var patch = new ToolStripMenuItem("Pa&tch");
        patch.DropDownItems.Add(Item("&Randomize", Keys.F5, Randomize));
        patch.DropDownItems.Add(Item("&Hold", Keys.F6, () => Flip(ParamId.Hold)));
        patch.DropDownItems.Add(Item("&Mute", Keys.F7, () => Flip(ParamId.Mute)));
        patch.DropDownItems.Add(new ToolStripSeparator());
        patch.DropDownItems.Add(Item("&Stop Morph", Keys.None, engine.CancelMorph));

        presetMenu.DropDownItems.Add(Item("&Previous", Keys.Control | Keys.Left, () => StepPreset(-1)));
        presetMenu.DropDownItems.Add(Item("&Next", Keys.Control | Keys.Right, () => StepPreset(1)));
        presetMenu.DropDownItems.Add(Item("&Random Factory Preset", Keys.Control | Keys.R, RandomFactoryPreset));
        presetMenu.DropDownItems.Add(Item("&Morph To…", Keys.Control | Keys.M, MorphTo));
        presetMenu.DropDownItems.Add(new ToolStripSeparator());
        presetMenu.DropDownItems.Add(Item("Re&scan Folders", Keys.None, library.Rescan));
        presetMenu.DropDownItems.Add(Item("Open &User Preset Folder", Keys.None, () => OpenFolder(library.UserFolder)));
        if (library.ContentFolder is { } content)
            presetMenu.DropDownItems.Add(Item("Open &Factory Content Folder", Keys.None, () => OpenFolder(content)));

        presetListStart = presetMenu.DropDownItems.Count;
        presetMenu.DropDownOpening += (_, _) => FillPresetList();

        // The two ways of the mapper and of the modulation that are still to be chosen by ear.
        foreach (var mode in Enum.GetValues<PickMode>())
        {
            var chosen = mode;
            var item = new ToolStripMenuItem($"Pick: {mode}") { Tag = mode };
            item.Click += (_, _) => SetPick(chosen);
            developMenu.DropDownItems.Add(item);
        }

        developMenu.DropDownItems.Add(new ToolStripSeparator());
        foreach (var tap in Enum.GetValues<ModulationTap>())
        {
            var chosen = tap;
            var item = new ToolStripMenuItem($"Tap: {tap}") { Tag = tap };
            item.Click += (_, _) => SetTap(chosen);
            developMenu.DropDownItems.Add(item);
        }

        developMenu.DropDownOpening += (_, _) => CheckDevelopMenu();

        var help = new ToolStripMenuItem("&Help");
        help.DropDownItems.Add(Item("&Keys…", Keys.F1, ShowKeys));
        help.DropDownItems.Add(Item("&About", Keys.None, ShowAbout));

        menu.Items.AddRange([file, audio, midiMenu, patch, presetMenu, developMenu, help]);
    }

    private void FillMidiMenu()
    {
        midiMenu.DropDownItems.Clear();
        var none = new ToolStripMenuItem("(no MIDI port)") { Checked = settings.MidiDevice is null };
        none.Click += (_, _) => SelectMidi(null);
        midiMenu.DropDownItems.Add(none);
        foreach (var entry in AudioDevices.MidiInputs())
        {
            var name = entry.Id;
            var item = new ToolStripMenuItem(MenuText(entry.Name)) { Checked = string.Equals(settings.MidiDevice, name, StringComparison.OrdinalIgnoreCase) };
            item.Click += (_, _) => SelectMidi(name);
            midiMenu.DropDownItems.Add(item);
        }

        midiMenu.DropDownItems.Add(new ToolStripSeparator());
        keyboardItem.Checked = settings.KeyboardMidi;
        midiMenu.DropDownItems.Add(keyboardItem);
        midiMenu.DropDownItems.Add(Item("Panic (All Notes Off)", Keys.F12, () =>
        {
            keyboard.ReleaseAll();
            engine.Midi.AllNotesOff();
        }));
    }

    private void SelectMidi(string? name)
    {
        settings.MidiDevice = name;
        if (!midi.Open(name) && midi.Error is not null)
            Notice(midi.Error);

        settings.Save();
    }

    // The two banks under the menu's own entries: each bank's root first, then a submenu a family.
    private void FillPresetList()
    {
        var items = presetMenu.DropDownItems;
        while (items.Count > presetListStart)
        {
            var last = items[^1];
            items.RemoveAt(items.Count - 1);
            last.Dispose();
        }

        AddBank(library.Factory, "Factory");
        AddBank(library.User, "User");
    }

    private void AddBank(IReadOnlyList<PresetInfo> bank, string title)
    {
        if (bank.Count == 0)
            return;

        var items = presetMenu.DropDownItems;
        items.Add(new ToolStripSeparator());
        items.Add(new ToolStripMenuItem(title) { Enabled = false });
        ToolStripMenuItem? family = null;
        foreach (var preset in bank)
        {
            var path = preset.Path;
            var item = new ToolStripMenuItem(MenuText(preset.Name)) { Checked = string.Equals(path, currentPresetPath, StringComparison.OrdinalIgnoreCase) };
            item.Click += (_, _) => LoadPreset(path);
            if (preset.Family.Length == 0)
            {
                items.Add(item);
                continue;
            }

            if (family is null || !string.Equals((string?)family.Tag, preset.Family, StringComparison.OrdinalIgnoreCase))
            {
                family = new ToolStripMenuItem(MenuText(preset.Family)) { Tag = preset.Family };
                items.Add(family);
            }

            family.DropDownItems.Add(item);
        }
    }

    private void CheckDevelopMenu()
    {
        foreach (var entry in developMenu.DropDownItems)
        {
            if (entry is ToolStripMenuItem item)
                item.Checked = item.Tag is PickMode mode ? mode == engine.Pick : item.Tag is ModulationTap tap && tap == engine.Tap;
        }
    }

    private void CheckRecordFormat()
    {
        foreach (ToolStripMenuItem item in recordFormatMenu.DropDownItems)
            item.Checked = item.Text == FormatName(settings.RecordFormat);
    }

    private void BuildToolbar()
    {
        recordButton.Click += (_, _) => ToggleRecording();
        holdButton.Click += (_, _) => engine.Parameters.Set(ParamId.Hold, holdButton.Checked);
        muteButton.Click += (_, _) => engine.Parameters.Set(ParamId.Mute, muteButton.Checked);

        ShowRecordState(null);
        toolbar.Items.Add(recordButton);
        toolbar.Items.Add(recordLabel);
        toolbar.Items.Add(new ToolStripSeparator());
        toolbar.Items.Add(Button("Audio…", "Audio & MIDI settings (Ctrl+,)", ShowSettings));
        toolbar.Items.Add(Button("Bounce…", "Render the patch to a WAV (Ctrl+B)", Bounce));
        toolbar.Items.Add(new ToolStripSeparator());
        toolbar.Items.Add(holdButton);
        toolbar.Items.Add(muteButton);
        toolbar.Items.Add(Button("Randomize", "Roll a patch (F5)", Randomize));
        toolbar.Items.Add(seedLabel);
    }

    private void BuildStatusBar()
    {
        statusBar.Items.AddRange([statusLabel, loadLabel, midiLabel, new ToolStripStatusLabel("L"), meterLeft, new ToolStripStatusLabel("R"), meterRight]);
    }

    private static ToolStripMenuItem Item(string text, Keys shortcut, Action action)
    {
        var item = new ToolStripMenuItem(text) { ShortcutKeys = shortcut };
        item.Click += (_, _) => action();

        return item;
    }

    private static ToolStripButton Button(string text, string tip, Action action)
    {
        var button = new ToolStripButton(text) { ToolTipText = tip, DisplayStyle = ToolStripItemDisplayStyle.Text };
        button.Click += (_, _) => action();

        return button;
    }

    // A menu reads "&" as the mark of a shortcut letter; a name is shown as it is.
    private static string MenuText(string name) => name.Replace("&", "&&");

    private static string FormatName(WavSampleFormat format) => format == WavSampleFormat.Pcm24 ? "24-bit PCM" : "32-bit float";

    // ---- The poll ----

    private void OnTick(object? sender, EventArgs e)
    {
        polls++;
        host.TakePeaks(out var l, out var r);
        meterL = MathF.Max(l, meterL * MeterDecay);
        meterR = MathF.Max(r, meterR * MeterDecay);
        meterLeft.Value = (int)(Math.Clamp(meterL, 0f, 1f) * 1000);
        meterRight.Value = (int)(Math.Clamp(meterR, 0f, 1f) * 1000);

        // The engine notes a fired Randomize at its control tick; with the stream stopped there
        // is no tick, so the trigger is taken here.
        if (engine.ConsumeRandomizeRequest())
        {
            Randomize();
        }
        else if (!host.IsRunning && engine.Parameters.GetBool(ParamId.Randomize))
        {
            engine.Parameters.Set(ParamId.Randomize, 0f);
            Randomize();
        }

        panel.Poll();
        if (polls % ToolbarEveryPolls == 0)
            SyncToolbar();

        if (polls % StatusEveryPolls == 0)
            UpdateStatus();
    }

    private void SyncToolbar()
    {
        var recorder = host.Recorder;
        ShowRecordState(recorder);
        if (recorder?.Error is not null)
            ToggleRecording();

        var hold = engine.Parameters.GetBool(ParamId.Hold);
        if (holdButton.Checked != hold)
            holdButton.Checked = hold;

        var mute = engine.Parameters.GetBool(ParamId.Mute);
        if (muteButton.Checked != mute)
            muteButton.Checked = mute;
    }

    // Idle, the button offers to record; while a recording runs it is red, counts the time and offers to save.
    private void ShowRecordState(WavRecorder? recorder)
    {
        if (recorder is null)
        {
            recordButton.Text = "● Rec";
            recordButton.ToolTipText = "Record the output to a WAV (F9)";
            recordButton.ResetBackColor();
            recordButton.ResetForeColor();
            recordItem.Text = "&Record";
            recordLabel.Text = "";
            return;
        }

        recordButton.Text = $"■ Save Rec  {TimeSpan.FromSeconds(recorder.SecondsWritten):mm\\:ss}";
        recordButton.ToolTipText = $"Recording to {recorder.Path} - click to stop and save it (F9)";
        recordButton.BackColor = RecordingRed;
        recordButton.ForeColor = Color.White;
        recordItem.Text = "&Save Recording";
        recordLabel.Text = $"{(recorder.FramesDropped > 0 ? "dropped " + recorder.FramesDropped : "")}{(recorder.Error is null ? "" : " · " + recorder.Error.Message)}";
    }

    private void UpdateStatus()
    {
        var inv = CultureInfo.InvariantCulture;
        statusLabel.Text = notice is not null && Environment.TickCount64 < noticeUntil ? notice : host.Description + (host.LastError is null ? "" : " - " + host.LastError);
        loadLabel.Text = host.IsRunning
            ? $"load {(host.Load * 100).ToString("0", inv)} % · overruns {host.Overruns} · {host.LastBlockFrames} frames · {host.DeviceLatencyMs} ms"
            : "audio off";
        var messages = midi.Messages;
        midiLabel.Text = $"MIDI: {midi.DeviceName ?? (settings.KeyboardMidi ? "keyboard" : "off")}{(messages != shownMidiMessages ? " ●" : "")}";
        shownMidiMessages = messages;
    }

    private void Notice(string text)
    {
        notice = text;
        noticeUntil = Environment.TickCount64 + NoticeMs;
        statusLabel.Text = text;
    }

    // ---- Audio and MIDI ----

    private void StartAudio()
    {
        if (!host.Start())
            Notice(host.LastError ?? "The audio device could not be started.");

        UpdateStatus();
    }

    private void RestartAudio()
    {
        var wasRecording = host.Recorder is not null;
        StartAudio();
        if (wasRecording)
            Notice("The recording was stopped because the stream restarted.");
    }

    private void ShowSettings()
    {
        using var dialog = new AudioSettingsDialog(settings, host);
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        var midiChanged = !string.Equals(dialog.Result.MidiDevice, settings.MidiDevice, StringComparison.OrdinalIgnoreCase);
        settings.CopyFrom(dialog.Result);
        settings.Save();
        CheckRecordFormat();
        keyboardItem.Checked = settings.KeyboardMidi;
        if (!settings.KeyboardMidi)
            keyboard.ReleaseAll();

        RestartAudio();
        if (midiChanged)
            SelectMidi(settings.MidiDevice);
    }

    private void SetPick(PickMode mode)
    {
        if (engine.Pick != mode)
            ChangeStopped(() => engine.Pick = mode, $"Pick: {mode}.");
    }

    private void SetTap(ModulationTap tap)
    {
        if (engine.Tap != tap)
            ChangeStopped(() => engine.Tap = tap, $"Tap: {tap}.");
    }

    // For what may not change under a running engine: the stream stops, the change is made, and
    // the engine starts afresh with it.
    private void ChangeStopped(Action change, string done)
    {
        var wasRunning = host.IsRunning;
        var wasRecording = host.Recorder is not null;
        host.Stop();
        change();
        if (wasRunning)
            StartAudio();

        Notice(wasRecording ? done + " The recording was stopped because the stream restarted." : done);
    }

    private void ToggleRecording()
    {
        var inv = CultureInfo.InvariantCulture;
        if (host.Recorder is { } running)
        {
            var finished = host.StopRecording() ?? running;
            ShowRecordState(null);
            Notice($"Recorded {finished.SecondsWritten.ToString("0.0", inv)} s to {finished.Path}{(finished.FramesDropped > 0 ? $" - {finished.FramesDropped} frames dropped" : "")}{(finished.Error is null ? "" : " - " + finished.Error.Message)}");
            return;
        }

        if (!host.IsRunning)
        {
            Notice("Start the audio stream before recording.");
            return;
        }

        try
        {
            var folder = settings.EffectiveRecordFolder;
            Directory.CreateDirectory(folder);
            var recorder = host.StartRecording(Path.Combine(folder, $"Conatus {DateTime.Now:yyyy-MM-dd HH-mm-ss}.wav"));
            ShowRecordState(recorder);
            Notice($"Recording to {recorder.Path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice("Recording failed: " + ex.Message);
        }
    }

    // ---- The patch ----

    private void Flip(ParamId id) => engine.Parameters.Set(id, !engine.Parameters.GetBool(id));

    private void Randomize()
    {
        var seed = Randomizer.RandomizeFromPanel(engine, seeds);
        var described = Randomizer.Describe(engine, seed);
        seedLabel.Text = $"seed {seed}";
        panel.Monitor.SetLastSeed(described);
        currentPresetPath = null;
        currentPresetName = $"random {seed}";
        UpdateTitle();
        Notice(described + " - type the seed into Randomize Seed to roll it again");
    }

    private void StepPreset(int step)
    {
        if (library.All.Count == 0)
            return;

        var index = library.IndexOf(currentPresetPath);
        index = index < 0 ? (step > 0 ? 0 : library.All.Count - 1) : (index + step + library.All.Count) % library.All.Count;
        LoadPreset(library.All[index].Path);
    }

    private void RandomFactoryPreset()
    {
        var bank = library.Factory.Count > 0 ? library.Factory : library.All;
        if (bank.Count == 0)
        {
            Notice("No presets found.");
            return;
        }

        LoadPreset(bank[seeds.NextInt(bank.Count)].Path);
    }

    private void NewPatch()
    {
        engine.ApplyPreset(new PresetState { Name = "Init", Seed = engine.Seed });
        currentPresetPath = null;
        currentPresetName = "Init";
        UpdateTitle();
        Notice("Init patch.");
    }

    private void OpenPreset()
    {
        using var dialog = new OpenFileDialog { Filter = $"Conatus presets|*{PresetIo.Extension}|All files|*.*", InitialDirectory = settings.LastPresetFolder ?? library.FactoryFolder ?? library.UserFolder };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        settings.LastPresetFolder = Path.GetDirectoryName(dialog.FileName);
        LoadPreset(dialog.FileName);
    }

    private void LoadPreset(string path)
    {
        PresetState state;
        try
        {
            state = PresetIo.Load(path);
            engine.ApplyPreset(state);
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
        {
            Notice($"Preset not loaded: {ex.Message}");
            return;
        }

        currentPresetPath = path;
        currentPresetName = state.Name;
        UpdateTitle();
        Notice(string.IsNullOrWhiteSpace(state.Description) ? $"Loaded {state.Name}" : $"Loaded {state.Name}: {state.Description}");
    }

    private void SavePreset(bool forceDialog)
    {
        var path = currentPresetPath;
        if (forceDialog || path is null || library.IsFactory(path))
        {
            Directory.CreateDirectory(library.UserFolder);
            using var dialog = new SaveFileDialog { Filter = $"Conatus presets|*{PresetIo.Extension}", InitialDirectory = library.SaveFolder(settings.LastPresetFolder), FileName = SafeFileName(currentPresetName) + PresetIo.Extension };
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;

            path = dialog.FileName;
            settings.LastPresetFolder = Path.GetDirectoryName(path);
        }
        else if (!OverwritePrompt.Confirm(this, path))
        {
            return;
        }

        var name = Path.GetFileNameWithoutExtension(path);
        try
        {
            PresetIo.Save(engine.CapturePreset(name), path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice("Preset not saved: " + ex.Message);
            return;
        }

        currentPresetPath = path;
        currentPresetName = name;
        library.Rescan();
        UpdateTitle();
        Notice($"Saved {path}");
    }

    private void MorphTo()
    {
        if (library.All.Count == 0)
        {
            Notice("No presets to morph to.");
            return;
        }

        using var picker = new PresetPickerDialog(library.All, "Morph to preset");
        if (picker.ShowDialog(this) != DialogResult.OK || picker.Selected is not { } target)
            return;

        try
        {
            engine.Morph(PresetIo.Load(target.Path), picker.Seconds);
            Notice($"Morphing to {target.Name} over {picker.Seconds.ToString("0.#", CultureInfo.InvariantCulture)} s.");
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or ArgumentException)
        {
            Notice($"Preset not loaded: {ex.Message}");
        }
    }

    private void LoadScale()
    {
        using var dialog = new OpenFileDialog { Filter = "Scala scales|*.scl|All files|*.*", Title = "Load a Scala scale as the User scale" };
        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            var scale = ScalaParser.ParseFile(dialog.FileName);
            engine.UserScale = scale;
            engine.Parameters.Set(ParamId.Scale, ParameterTable.Scales.Count - 1);
            Notice($"User scale: {scale.Name} ({scale.DegreesCents.Count} pitches every {scale.PeriodCents.ToString("0.#", CultureInfo.InvariantCulture)} cents), selected.");
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
        {
            Notice("Scale not loaded: " + ex.Message);
        }
    }

    private void Bounce()
    {
        using var dialog = new BounceDialog(engine, settings, host.SampleRate, currentPresetName);
        dialog.ShowDialog(this);
    }

    // ---- Help ----

    private void ShowKeys()
    {
        MessageBox.Show(this,
            "F5 Randomize · F6 Hold · F7 Mute · F9 Record / save the recording · F12 All notes off\n\n" +
            "Ctrl+N Init patch · Ctrl+O / Ctrl+S Open / save preset · Ctrl+Left / Right previous / next preset · Ctrl+R random factory preset · Ctrl+M morph · Ctrl+B bounce · Ctrl+, audio settings\n\n" +
            "Computer keyboard (when on): Z to M one octave with S D G H J as sharps, Q to P the next octave with the digits as sharps, minus / equals move it an octave.\n\n" +
            "Developer panel: the box in front of a parameter locks it against Randomize; double-click a value to type one, as it is shown (20 ms, -6 dB, 25 %).",
            "Keys");
    }

    private void ShowAbout()
    {
        var page = new TaskDialogPage
        {
            Caption = "About Conatus",
            Heading = $"Conatus {Application.ProductVersion}",
            Text = "An eight-oscillator drift synth.",
            Footnote = new TaskDialogFootnote($"Settings: {HostSettings.FilePath}\nFactory presets: {library.FactoryFolder ?? "(not found)"}\nUser presets: {library.UserFolder}"),
            Buttons = { TaskDialogButton.OK },
        };
        TaskDialog.ShowDialog(this, page);
    }

    private void UpdateTitle() => Text = $"Conatus — {currentPresetName}";

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();

        return string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c));
    }

    private void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Notice(ex.Message);
        }
    }
}
