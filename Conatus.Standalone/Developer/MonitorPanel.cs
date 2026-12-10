using System.Globalization;
using System.Text;
using Conatus.Engine;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;
using Conatus.Engine.Playing;
using Conatus.Standalone.Audio;
using Conatus.Standalone.Input;

namespace Conatus.Standalone.Developer;

/// <summary>
/// What the engine is doing that no parameter shows, read only: the scale in use, the note
/// played and the envelope, what each of the eight voices gets from the rings and its marker -
/// the pitch it is tuned to, its delay time, its cutoff, the voice it listens to, its place
/// between the speakers - the limiter, a morph under way, and the MIDI that comes in. With it
/// the two things that are neither a parameter nor a setting: letting every note go, and
/// stopping a morph.
/// </summary>
internal sealed class MonitorPanel : UserControl
{
    private const int CaptionWidth = 160;
    private const int ValueWidth = 720;

    private readonly ConatusEngine engine;
    private readonly MidiHost midi;
    private readonly KeyboardMidi keyboard;
    private readonly TableLayoutPanel table;
    private readonly Dictionary<string, Label> values = new();
    private readonly float[] snapshot = new float[ParameterTable.Count];
    private readonly VoiceMap map = new();
    private readonly StringBuilder lines = new();
    private string lastSeedText = "none yet";

    public MonitorPanel(ConatusEngine engine, MidiHost midi, KeyboardMidi keyboard)
    {
        this.engine = engine;
        this.midi = midi;
        this.keyboard = keyboard;
        AutoScroll = true;

        table = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8), Location = new Point(0, 0) };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, CaptionWidth));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ValueWidth));
        foreach (var name in new[] { "Engine", "Scale", "Note", "Envelope" })
            AddRow(name);

        AddRow("Voices", new Font(FontFamily.GenericMonospace, Font.Size));
        foreach (var name in new[] { "Limiter", "Morph", "MIDI input", "Last note / controller", "Held / bend / wheel", "Computer keyboard", "Last random seed" })
            AddRow(name);

        var actions = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = true, Width = ValueWidth };
        var allOff = new Button { Text = "All notes off", AutoSize = true };
        allOff.Click += (_, _) =>
        {
            keyboard.ReleaseAll();
            engine.Midi.AllNotesOff();
        };
        var cancelMorph = new Button { Text = "Stop morph", AutoSize = true };
        cancelMorph.Click += (_, _) => engine.CancelMorph();
        actions.Controls.AddRange([allOff, cancelMorph]);

        table.Controls.Add(new Label { Text = "Actions", AutoSize = true, Padding = new Padding(0, 6, 0, 0) }, 0, table.RowCount);
        table.Controls.Add(actions, 1, table.RowCount);
        table.RowCount++;
        Controls.Add(table);
    }

    public void SetLastSeed(string text) => lastSeedText = text;

    public void Poll()
    {
        var inv = CultureInfo.InvariantCulture;
        var bank = engine.Parameters;
        bank.CopyTo(snapshot);
        RingMapper.Map(snapshot, engine.Pick, map);

        Set("Engine", $"{engine.SampleRate.ToString("0", inv)} Hz · seed {engine.Seed} · pick {engine.Pick.ToString().ToLowerInvariant()} · tap {engine.Tap.ToString().ToLowerInvariant()}");
        var scale = engine.ActiveScale;
        Set("Scale", $"{scale.Name} in {ParameterTable.RootNotes[bank.GetInt(ParamId.ScaleRoot)]} ({scale.DegreesCents.Count} pitches every {scale.PeriodCents.ToString("0.#", inv)} ct) · A4 {ParameterTable.Get(ParamId.TuningA4).Format(snapshot[(int)ParamId.TuningA4])}");
        var gate = bank.GetBool(ParamId.Hold) ? "held open" : engine.Midi.HeldCount > 0 ? "open" : "closed";
        Set("Note", $"{NoteNames.Name(engine.Note)} ({engine.Note}) · gate {gate}");
        Set("Envelope", Bar(engine.EnvelopeLevel) + " " + engine.EnvelopeLevel.ToString("0.000", inv));
        Set("Voices", VoicesText());
        Set("Limiter", !engine.LimiterOn ? "off" : engine.LimiterReductionDb > 0f ? $"holding the sound down by {engine.LimiterReductionDb.ToString("0.0", inv)} dB" : "on, not reached");
        Set("Morph", engine.IsMorphing ? $"{(engine.MorphProgress * 100).ToString("0", inv)} %" : "none");
        Set("MIDI input", midi.DeviceName is null ? "no port open" + (midi.Error is null ? "" : " - " + midi.Error) : $"{midi.DeviceName} · {midi.Messages} messages{(midi.Error is null ? "" : " - " + midi.Error)}");
        Set("Last note / controller", $"{(midi.LastNote >= 0 ? NoteNames.Name(midi.LastNote) + " velocity " + midi.LastVelocity : "-")} · {(midi.LastController >= 0 ? "CC " + midi.LastController + " = " + midi.LastControllerValue : "-")}");
        Set("Held / bend / wheel", $"{engine.Midi.HeldCount} held · velocity {engine.Midi.Velocity.ToString("0.00", inv)} · bend {engine.Midi.Bend.ToString("+0.00;-0.00;0.00", inv)} · wheel {engine.Midi.Wheel.ToString("0.00", inv)} · pressure {engine.Midi.Aftertouch.ToString("0.00", inv)}");
        Set("Computer keyboard", $"Z = {NoteNames.Name(keyboard.BaseNote)}, Q = {NoteNames.Name(keyboard.BaseNote + 12)} · {keyboard.HeldCount} keys down · minus / equals move it an octave");
        Set("Last random seed", lastSeedText);
    }

    /// <summary>The eight voices as the mapper and the pitch layer have them now, one line each.</summary>
    private string VoicesText()
    {
        var inv = CultureInfo.InvariantCulture;
        lines.Clear();
        lines.Append("voice     x     y   pitch               delay      cutoff  hears    pan");
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
        {
            var x = snapshot[(int)ParameterTable.Voice(v, VoiceAxis.X)];
            var y = snapshot[(int)ParameterTable.Voice(v, VoiceAxis.Y)];
            var delay = map.DelaySeconds[v] < 1f ? (map.DelaySeconds[v] * 1000f).ToString("0.0", inv) + " ms" : map.DelaySeconds[v].ToString("0.00", inv) + " s";
            var cutoff = map.CutoffHz[v] >= 1000f ? (map.CutoffHz[v] / 1000f).ToString("0.00", inv) + " kHz" : map.CutoffHz[v].ToString("0", inv) + " Hz";
            lines.AppendLine();
            lines.Append(inv, $"  {v + 1}    {x:0.00}  {y:0.00}   {NoteNames.Name(engine.VoicePitch(v)),-16} {delay,9}  {cutoff,10}  {map.Source[v] + 1,5}  {map.Pan[v],5:+0.00;-0.00;0.00}");
        }

        lines.AppendLine();
        lines.Append(inv, $"depth: pitch {map.FmDepth:0.00}, level {map.AmDepth:0.00}");

        return lines.ToString();
    }

    private static string Bar(float value)
    {
        var filled = Math.Clamp((int)MathF.Round(value * 20f), 0, 20);

        return "[" + new string('#', filled) + new string('.', 20 - filled) + "]";
    }

    private void AddRow(string name, Font? font = null)
    {
        var caption = new Label { Text = name, AutoSize = true, Padding = new Padding(0, 4, 0, 4) };
        var value = new Label { Text = "", AutoSize = true, Padding = new Padding(0, 4, 0, 4), MaximumSize = new Size(ValueWidth, 0) };
        if (font is not null)
            value.Font = font;

        values[name] = value;
        table.Controls.Add(caption, 0, table.RowCount);
        table.Controls.Add(value, 1, table.RowCount);
        table.RowCount++;
    }

    private void Set(string name, string text)
    {
        var label = values[name];
        if (label.Text != text)
            label.Text = text;
    }
}
