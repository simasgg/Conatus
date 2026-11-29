using System.Diagnostics;
using System.Globalization;
using Conatus.Dsp.Reverb;
using Conatus.Dsp.Voices;
using Conatus.Engine;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;
using Conatus.Engine.Playing;
using Conatus.Engine.Presets;
using Conatus.Engine.Scales;
using Conatus.TestHarness;

// Offline render harness: the engine -> WAV, no GUI, no DAW.
//   Usage: Conatus.TestHarness [options]
//     --seconds <n>        length to render (default 10)
//     --rate <hz>          sample rate (default 48000)
//     --block <n>          block size the render is cut into (default 512)
//     --midi <path>        play a standard MIDI file into the engine: notes, pitch bend,
//                          controllers, pressure. Its start is the file's start
//     --note <n>           without a MIDI file one key is held from before the run-up to the end
//                          of the file: this one, as a number or a name (default C3, 48)
//     --scl <path>         read a Scala file as the user scale and select it
//     --preset <name|path> start from a preset: a .conatus file, or a name (or Family/Name) looked
//                          up in the factory bank and then in the player's
//     --seed <n>           roll a patch from this seed, and start the engine from it; without it
//                          the preset is rendered, or the init patch
//     --scope <all|rings|field|sound>  what the roll touches (default all)
//     --amount <0-1>       how far the patch goes toward the roll (default 1)
//     --lock <Name>        leave this parameter out of the roll (repeatable)
//     --set <Name=Value>   override one parameter (enum name or display name; repeatable). A bare
//                          number is the stored value ("Voice3X=0.9", "Attack=0.02", "Volume=-6");
//                          anything else is read as the panel shows it ("Attack=20 ms",
//                          "PitchSpread=25 %", "Scale=Dorian"). Applied after a --seed roll
//     --save-preset <path> write the patch as it is after all of the above to a .conatus file
//     --preset-name <name> the name stored in that file (default: the file's name)
//     --describe <text>    the description stored in that file
//     --morph <at> <seconds> <name|path>  from that time into the file, travel to a preset over
//                          so many seconds (repeatable)
//     --no-limiter         render without the limiter at the end of the chain
//     --at <seconds> <Name=Value>  change a parameter at that time into the file (repeatable)
//     --ramp <from> <to> <Name=Value>  move a parameter in a straight line from where it is at
//                          <from> seconds to the value at <to> seconds (repeatable)
//     --orbit <distance>   let every marker circle the place it has, each on a loop of its own
//                          length, this far from it (0-1 of the field): what the patch does when
//                          its markers move by themselves
//     --pick <projected|stepped>   how a marker picks from a ring (default projected)
//     --tap <voice|oscillator>     where the voices listen to each other (default voice)
//     --preroll <seconds>  let the engine run this long before the file starts, so the delay
//                          lines are full and no voice enters late (default 1)
//     --fade <ms>          fade the file in and out over this long, so its edges do not tick
//                          (default 10; 0 = none)
//     --out <path>         output file (default ./conatus_out.wav, 24-bit stereo)
//     --dump-params        print the parameter table and exit
const int RampStep = 32;
const double OrbitBaseSeconds = 9.0;
const double OrbitStepSeconds = 2.3;
const double OrbitRatio = 1.37;

var seconds = 10.0;
var sampleRate = 48000;
var block = 512;
var preroll = 1.0;
var fadeMs = 10.0;
var outputPath = Path.GetFullPath("conatus_out.wav");
var overrides = new List<(ParamInfo Info, float Value)>();
var changes = new List<(double Seconds, ParamInfo Info, float Value)>();
var ramps = new List<Ramp>();
var pick = PickMode.Projected;
var tap = ModulationTap.Voice;
var orbit = 0.0;
ulong? seed = null;
var scope = RandomizeScope.All;
var amount = 1f;
var locked = new List<ParamInfo>();
string? presetName = null;
string? savePresetPath = null;
string? savePresetName = null;
string? savePresetDescription = null;
var morphs = new List<(double Seconds, float Length, string Preset)>();
var limiter = true;
string? midiPath = null;
string? scalaPath = null;
var heldNote = ConatusEngine.DefaultNote;
var dumpParams = false;

for (var i = 0; i < args.Length; i++)
{
    var a = args[i];
    var hasValue = i + 1 < args.Length;
    if (Is(a, "--seconds") && hasValue)
        seconds = double.Parse(args[++i], CultureInfo.InvariantCulture);
    else if (Is(a, "--rate") && hasValue)
        sampleRate = int.Parse(args[++i], CultureInfo.InvariantCulture);
    else if (Is(a, "--block") && hasValue)
        block = int.Parse(args[++i], CultureInfo.InvariantCulture);
    else if (Is(a, "--preroll") && hasValue)
        preroll = double.Parse(args[++i], CultureInfo.InvariantCulture);
    else if (Is(a, "--fade") && hasValue)
        fadeMs = double.Parse(args[++i], CultureInfo.InvariantCulture);
    else if (Is(a, "--out") && hasValue)
        outputPath = Path.GetFullPath(args[++i]);
    else if (Is(a, "--seed") && hasValue)
        seed = ulong.Parse(args[++i], CultureInfo.InvariantCulture);
    else if (Is(a, "--preset") && hasValue)
        presetName = args[++i];
    else if (Is(a, "--save-preset") && hasValue)
        savePresetPath = Path.GetFullPath(args[++i]);
    else if (Is(a, "--preset-name") && hasValue)
        savePresetName = args[++i];
    else if (Is(a, "--describe") && hasValue)
        savePresetDescription = args[++i];
    else if (Is(a, "--amount") && hasValue)
        amount = float.Parse(args[++i], CultureInfo.InvariantCulture);
    else if (Is(a, "--no-limiter"))
        limiter = false;
    else if (Is(a, "--scope") && hasValue)
    {
        if (!Enum.TryParse(args[++i], true, out scope) || !Enum.IsDefined(scope))
        {
            Console.WriteLine($"--scope takes all, rings, field or sound, not '{args[i]}'.");
            return 1;
        }
    }
    else if (Is(a, "--lock") && hasValue)
    {
        if (ParameterTable.Find(args[++i]) is not { } lockedInfo)
        {
            Console.WriteLine($"Unknown parameter '{args[i]}'. Use --dump-params to list them.");
            return 1;
        }

        locked.Add(lockedInfo);
    }
    else if (Is(a, "--morph") && i + 3 < args.Length)
    {
        var at = double.Parse(args[++i], CultureInfo.InvariantCulture);
        var length = float.Parse(args[++i], CultureInfo.InvariantCulture);
        morphs.Add((at, length, args[++i]));
    }
    else if (Is(a, "--orbit") && hasValue)
        orbit = double.Parse(args[++i], CultureInfo.InvariantCulture);
    else if (Is(a, "--midi") && hasValue)
        midiPath = Path.GetFullPath(args[++i]);
    else if (Is(a, "--scl") && hasValue)
        scalaPath = Path.GetFullPath(args[++i]);
    else if (Is(a, "--note") && hasValue)
    {
        if (!TryReadNote(args[++i], out heldNote))
        {
            Console.WriteLine($"--note takes a MIDI note number or a name such as C3 or F#2, not '{args[i]}'.");
            return 1;
        }
    }
    else if (Is(a, "--pick") && hasValue)
    {
        if (!Enum.TryParse(args[++i], true, out pick))
        {
            Console.WriteLine($"--pick takes projected or stepped, not '{args[i]}'.");
            return 1;
        }
    }
    else if (Is(a, "--tap") && hasValue)
    {
        if (!Enum.TryParse(args[++i], true, out tap))
        {
            Console.WriteLine($"--tap takes voice or oscillator, not '{args[i]}'.");
            return 1;
        }
    }
    else if (Is(a, "--set") && hasValue)
    {
        if (!TryReadAssignment(args[++i], out var info, out var value))
            return 1;

        overrides.Add((info, value));
    }
    else if (Is(a, "--at") && i + 2 < args.Length)
    {
        var at = double.Parse(args[++i], CultureInfo.InvariantCulture);
        if (!TryReadAssignment(args[++i], out var info, out var value))
            return 1;

        changes.Add((at, info, value));
    }
    else if (Is(a, "--ramp") && i + 3 < args.Length)
    {
        var from = double.Parse(args[++i], CultureInfo.InvariantCulture);
        var to = double.Parse(args[++i], CultureInfo.InvariantCulture);
        if (!TryReadAssignment(args[++i], out var info, out var value))
            return 1;

        ramps.Add(new Ramp(from, to, info, value));
    }
    else if (Is(a, "--dump-params"))
        dumpParams = true;
    else
    {
        Console.WriteLine($"Unknown argument '{a}'.");
        return 1;
    }
}

if (dumpParams)
{
    DumpParameters();
    return 0;
}

if (seconds <= 0 || sampleRate <= 0 || block <= 0 || preroll < 0 || fadeMs < 0)
{
    Console.WriteLine("--seconds, --rate and --block must be positive; --preroll and --fade cannot be negative.");
    return 1;
}

var engine = new ConatusEngine { Pick = pick, Tap = tap, LimiterOn = limiter };
var bank = engine.Parameters;

// One library for everything that names a preset: the factory bank it finds from here, and the player's.
var library = new PresetLibrary(Directory.GetCurrentDirectory());
string? presetShown = null;
if (presetName is not null)
{
    if (!TryLoadPreset(library, presetName, out var state, out var presetPath))
        return 1;

    engine.ApplyPreset(state);
    presetShown = state.Name;
    Console.WriteLine($"Preset: {state.Name}  ({presetPath})");
    if (!string.IsNullOrWhiteSpace(state.Description))
        Console.WriteLine($"        {state.Description}");
}

var morphTargets = new List<(double Seconds, float Length, PresetState State)>();
foreach (var (at, length, name) in morphs)
{
    if (!TryLoadPreset(library, name, out var state, out _))
        return 1;

    morphTargets.Add((at, length, state));
}

morphTargets.Sort((x, y) => x.Seconds.CompareTo(y.Seconds));
foreach (var info in locked)
    engine.Locks[info.Index] = true;

if (seed is { } rolled)
    Randomizer.Randomize(engine, rolled, scope, amount);

if (scalaPath is not null)
{
    try
    {
        engine.UserScale = ScalaParser.ParseFile(scalaPath);
    }
    catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"Cannot read {scalaPath}: {e.Message}");
        return 1;
    }

    bank.Set(ParamId.Scale, ParameterTable.Scales.Count - 1);
}

var midiEvents = new List<(int Frame, TimedMidi Message)>();
if (midiPath is not null)
{
    try
    {
        foreach (var message in MidiFile.Read(midiPath))
            midiEvents.Add(((int)Math.Min(int.MaxValue, message.Seconds * sampleRate), message));
    }
    catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"Cannot read {midiPath}: {e.Message}");
        return 1;
    }
}

foreach (var (info, value) in overrides)
{
    bank.Set(info.Id, value);
    Console.WriteLine($"Set   : {info.Name} = {info.Format(bank.Get(info.Id))}");
}

if (savePresetPath is not null)
{
    var state = engine.CapturePreset(savePresetName ?? Path.GetFileNameWithoutExtension(savePresetPath), savePresetDescription);
    if (seed is { } kept)
        state.Seed = kept;

    PresetIo.Save(state, savePresetPath);
    Console.WriteLine($"Saved : {savePresetPath}  ({state.Parameters.Count} parameters, seed {state.Seed})");
}

// With no MIDI file to play, a key goes down before the engine starts and stays down: the
// envelope has long settled when the file begins, and what is heard is the patch itself.
var firstNote = heldNote;
if (midiPath is null)
{
    engine.Midi.NoteOn(heldNote, 100);
}
else
{
    var notes = midiEvents.Where(e => e.Message.Kind == MidiKind.NoteOn).Select(e => e.Message.Data1).ToList();
    firstNote = notes.Count > 0 ? notes[0] : ConatusEngine.DefaultNote;
    var last = midiEvents.Count > 0 ? midiEvents[^1].Message.Seconds : 0.0;
    Console.WriteLine(FormattableString.Invariant($"MIDI  : {midiPath}  ({midiEvents.Count} messages, {notes.Count} notes, the last at {last:0.00} s)"));
    Console.WriteLine($"Notes : {string.Join(" ", notes.Take(32).Select(n => NoteName(n)))}{(notes.Count > 32 ? " ..." : "")}");
}

engine.Prepare(sampleRate, block);
if (seed is { } start)
    engine.Reset(start);

var origin = presetShown is null ? "init" : $"preset {presetShown}";
if (seed is { } shown)
    origin = string.Create(CultureInfo.InvariantCulture, $"{(presetShown is null ? "" : origin + ", ")}seed {shown} ({scope.ToString().ToLowerInvariant()}, amount {amount:0.##}{(locked.Count > 0 ? $", {locked.Count} locked" : "")})");

PrintPatch(engine, pick, tap, origin, firstNote, midiPath is null ? "held" : "MIDI file's first");

var total = (int)(seconds * sampleRate);
var left = new float[total];
var right = new float[total];
var clock = Stopwatch.StartNew();

// The run-up is rendered and thrown away: a host's engine has long been running when a note starts.
var scratchLeft = new float[block];
var scratchRight = new float[block];
for (var remaining = (int)(preroll * sampleRate); remaining > 0; remaining -= block)
    engine.Process(scratchLeft, scratchRight, 0, Math.Min(block, remaining));

changes.Sort((x, y) => x.Seconds.CompareTo(y.Seconds));
foreach (var ramp in ramps)
{
    ramp.First = (int)(ramp.From * sampleRate);
    ramp.Last = Math.Max(ramp.First, (int)(ramp.To * sampleRate));
}

// Where each marker is when the file starts: the middle of its orbit.
var home = new float[ParameterTable.VoiceCount * ParameterTable.VoiceAxisCount];
for (var k = 0; k < home.Length; k++)
    home[k] = bank.Get(ParamId.Voice1X + k);

if (orbit > 0)
    Console.WriteLine(FormattableString.Invariant($"Orbit : every marker circles its place, {orbit:0.00} of the field away, on loops of 9 to 34 s"));

var next = 0;
var nextMidi = 0;
var nextMorph = 0;
var heldDown = 0f;
for (var pos = 0; pos < total;)
{
    for (; next < changes.Count && (int)(changes[next].Seconds * sampleRate) <= pos; next++)
    {
        var (at, info, value) = changes[next];
        bank.Set(info.Id, value);
        Console.WriteLine(FormattableString.Invariant($"At {at,5:0.00} s: {info.Name} = {info.Format(bank.Get(info.Id))}"));
    }

    for (; nextMidi < midiEvents.Count && midiEvents[nextMidi].Frame <= pos; nextMidi++)
        Send(engine.Midi, midiEvents[nextMidi].Message);

    for (; nextMorph < morphTargets.Count && (int)(morphTargets[nextMorph].Seconds * sampleRate) <= pos; nextMorph++)
    {
        var (at, over, state) = morphTargets[nextMorph];
        engine.Morph(state, over);
        Console.WriteLine(FormattableString.Invariant($"At {at,5:0.00} s: morph to {state.Name} over {over:0.##} s"));
    }

    // A block ends where the next change or the next MIDI message begins, so each lands on its
    // sample in any block size.
    var length = Math.Min(block, total - pos);
    if (next < changes.Count)
        length = Math.Min(length, (int)(changes[next].Seconds * sampleRate) - pos);

    if (nextMidi < midiEvents.Count)
        length = Math.Min(length, midiEvents[nextMidi].Frame - pos);

    if (nextMorph < morphTargets.Count)
        length = Math.Min(length, (int)(morphTargets[nextMorph].Seconds * sampleRate) - pos);

    // Each marker goes round its own figure: across in one time, up and down in a longer one,
    // and no two markers in the same times, so the eight never line up twice the same way.
    if (orbit > 0)
    {
        var t = (double)pos / sampleRate;
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
        {
            var across = OrbitBaseSeconds + OrbitStepSeconds * v;
            bank.Set(ParameterTable.Voice(v, VoiceAxis.X), (float)(home[2 * v] + orbit * Math.Sin(2.0 * Math.PI * t / across)));
            bank.Set(ParameterTable.Voice(v, VoiceAxis.Y), (float)(home[2 * v + 1] + orbit * Math.Sin(2.0 * Math.PI * t / (across * OrbitRatio))));
        }

        length = Math.Min(length, RampStep);
    }

    // A ramp is a new value every few samples: fine enough that the engine's own glides make a line of it.
    foreach (var ramp in ramps)
    {
        if (ramp.Done)
            continue;

        if (pos < ramp.First)
        {
            length = Math.Min(length, ramp.First - pos);
            continue;
        }

        if (!ramp.Started)
        {
            ramp.Started = true;
            ramp.Start = bank.Get(ramp.Info.Id);
            Console.WriteLine(FormattableString.Invariant($"{ramp.From,5:0.00}-{ramp.To:0.00} s: {ramp.Info.Name} {ramp.Info.Format(ramp.Start)} -> {ramp.Info.Format(ramp.Target)}"));
        }

        if (pos >= ramp.Last)
        {
            bank.Set(ramp.Info.Id, ramp.Target);
            ramp.Done = true;
            continue;
        }

        var along = (pos - ramp.First) / (double)(ramp.Last - ramp.First);
        bank.Set(ramp.Info.Id, (float)(ramp.Start + (ramp.Target - ramp.Start) * along));
        length = Math.Min(length, Math.Min(RampStep, ramp.Last - pos));
    }

    engine.Process(left, right, pos, length);
    heldDown = MathF.Max(heldDown, engine.LimiterReductionDb);
    pos += length;
}

clock.Stop();
Fade(left, right, (int)(fadeMs * sampleRate / 1000.0));
Analyze(left, right, sampleRate);
Console.WriteLine(!limiter ? "Limit : off" : heldDown > 0f ? FormattableString.Invariant($"Limit : held the sound down by up to {heldDown:0.0} dB") : "Limit : never reached");

new WavFile { SampleRate = sampleRate, Left = left, Right = right }.Write(outputPath);
var rendered = seconds + preroll;
Console.WriteLine(FormattableString.Invariant($"Speed : {rendered:0.#} s in {clock.Elapsed.TotalSeconds:0.00} s ({rendered / Math.Max(1e-9, clock.Elapsed.TotalSeconds):0}x real time)"));
Console.WriteLine($"Output: {outputPath}  ({total} frames @ {sampleRate} Hz, {seconds.ToString("0.#", CultureInfo.InvariantCulture)} s)");
return 0;

static bool Is(string arg, string name) => arg.Equals(name, StringComparison.OrdinalIgnoreCase);

// A preset by its path, or by its name in the factory bank and then in the player's.
static bool TryLoadPreset(PresetLibrary library, string nameOrPath, out PresetState state, out string path)
{
    state = null!;
    path = library.Find(nameOrPath) ?? "";
    if (path.Length == 0)
    {
        Console.WriteLine($"Preset '{nameOrPath}' not found: it is not a file, and neither the factory bank ({library.FactoryFolder ?? "none found"}) nor {library.UserFolder} has one of that name.");
        return false;
    }

    try
    {
        state = PresetIo.Load(path);
    }
    catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"Cannot read {path}: {e.Message}");
        return false;
    }

    return true;
}

static void Send(MidiInput midi, TimedMidi message)
{
    switch (message.Kind)
    {
        case MidiKind.NoteOn:
            midi.NoteOn(message.Data1, message.Data2);
            break;
        case MidiKind.NoteOff:
            midi.NoteOff(message.Data1);
            break;
        case MidiKind.PitchBend:
            midi.PitchBend(message.Data1);
            break;
        case MidiKind.ControlChange:
            midi.ControlChange(message.Data1, message.Data2);
            break;
        case MidiKind.Aftertouch:
            midi.ChannelAftertouch(message.Data1);
            break;
    }
}

// A MIDI note number, or a name: a letter, an optional # or b, and the octave, with C4 = 60.
static bool TryReadNote(string text, out int note)
{
    if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out note))
        return note is >= 0 and <= 127;

    note = 0;
    var name = text.Trim();
    var letter = name.Length > 0 ? "C D EF G A B".IndexOf(char.ToUpperInvariant(name[0])) : -1;
    if (letter < 0)
        return false;

    var rest = name[1..];
    if (rest.StartsWith('#'))
    {
        letter++;
        rest = rest[1..];
    }
    else if (rest.StartsWith('b'))
    {
        letter--;
        rest = rest[1..];
    }

    if (!int.TryParse(rest, NumberStyles.Integer, CultureInfo.InvariantCulture, out var octave))
        return false;

    note = (octave + 1) * 12 + letter;

    return note is >= 0 and <= 127;
}

// The nearest key's name, and how many cents the pitch lies from it when it is not on a key.
static string NoteName(float note)
{
    var key = (int)MathF.Round(note);
    var cents = (note - key) * 100f;
    var name = $"{ParameterTable.RootNotes[(key % 12 + 12) % 12]}{(int)Math.Floor(key / 12.0) - 1}";

    return MathF.Abs(cents) < 0.05f ? name : $"{name} {cents.ToString("+0.0;-0.0", CultureInfo.InvariantCulture)} ct";
}

// "Name=Value": a bare number is the stored value, anything else is read as the panel shows it.
static bool TryReadAssignment(string text, out ParamInfo info, out float value)
{
    info = null!;
    value = 0f;
    var parts = text.Split('=', 2);
    if (parts.Length != 2)
    {
        Console.WriteLine($"Expected Name=Value, got '{text}'.");
        return false;
    }

    var found = ParameterTable.Find(parts[0].Trim());
    if (found is null)
    {
        Console.WriteLine($"Unknown parameter '{parts[0].Trim()}'. Use --dump-params to list them.");
        return false;
    }

    info = found;
    var valueText = parts[1].Trim();
    if (float.TryParse(valueText, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || ParameterText.TryParse(info, valueText, out value))
        return true;

    Console.WriteLine($"'{valueText}' is not a value for {info.Name} (for example {info.Format(info.Default)}).");
    return false;
}

static void DumpParameters()
{
    Console.WriteLine($"{"#",3}  {"Id",-16} {"Name",-17} {"Short",-8} {"Group",-11} {"Kind",-10} {"Range",-22} {"Default",-9} Flags");
    foreach (var p in ParameterTable.All)
    {
        var range = p.Kind == ParamKind.Choice ? string.Join("/", p.Choices) : $"{p.Format(p.Min)} .. {p.Format(p.Max)}";
        if (range.Length > 22)
            range = range[..19] + "...";

        Console.WriteLine($"{p.Index,3}  {p.Id,-16} {p.Name,-17} {p.ShortName,-8} {ParameterTable.GroupName(p.Group),-11} {p.Kind,-10} {range,-22} {p.Format(p.Default),-9} {(p.Flags == ParamFlags.None ? "-" : p.Flags.ToString())}");
    }

    Console.WriteLine($"{ParameterTable.Count} parameters, {ParameterTable.All.Count(p => p.CanDrift)} of them can drift.");
}

// The patch as the mapper reads it at the start of the render: how it is played, the six rings,
// then what each voice gets from them on one note.
static void PrintPatch(ConatusEngine engine, PickMode pick, ModulationTap tap, string origin, int note, string noteIs)
{
    var inv = CultureInfo.InvariantCulture;
    var bank = engine.Parameters;
    var values = new float[bank.Count];
    bank.CopyTo(values);
    var map = new VoiceMap();
    RingMapper.Map(values, pick, map);
    var scale = engine.ActiveScale;
    var root = bank.GetInt(ParamId.ScaleRoot);

    string Shown(ParamId id) => ParameterTable.Get(id).Format(values[(int)id]);

    Console.WriteLine($"Patch : {origin}, pick {pick.ToString().ToLowerInvariant()}, tap {tap.ToString().ToLowerInvariant()}");
    Console.WriteLine($"Scale : {scale.Name} in {ParameterTable.RootNotes[root]} ({scale.DegreesCents.Count} pitches every {scale.PeriodCents.ToString("0.#", inv)} ct), A4 {Shown(ParamId.TuningA4)}; the {noteIs} note is {NoteName(note)}");
    Console.WriteLine($"Play  : attack {Shown(ParamId.Attack)}, decay {Shown(ParamId.Decay)}, sustain {Shown(ParamId.Sustain)}, release {Shown(ParamId.Release)}, glide {Shown(ParamId.Glide)}, hold {Shown(ParamId.Hold).ToLowerInvariant()}, bend {Shown(ParamId.BendRange)}");
    var tail = PlateReverb.DecaySeconds(values[(int)ParamId.ReverbDecay]) * PlateReverb.SizeScale(values[(int)ParamId.ReverbSize]);
    Console.WriteLine(values[(int)ParamId.ReverbMix] <= 0f
        ? "Reverb: none (mix 0 %)"
        : string.Create(inv, $"Reverb: size {Shown(ParamId.ReverbSize)}, decay {Shown(ParamId.ReverbDecay)} (a tail of about {tail:0.0} s), lean {Shown(ParamId.ReverbLean)}, diffuse {Shown(ParamId.ReverbDiffuse)}, color {Shown(ParamId.ReverbColor)}, wander {Shown(ParamId.ReverbWander)}, mix {Shown(ParamId.ReverbMix)}"));
    Console.WriteLine($"Output: EQ low {Shown(ParamId.EqLow)}, high {Shown(ParamId.EqHigh)}, volume {Shown(ParamId.Volume)}, mute {Shown(ParamId.Mute).ToLowerInvariant()}, limiter {(engine.LimiterOn ? "on" : "off")}");
    Console.Write("Rings :");
    foreach (var ring in Enum.GetValues<RingId>())
    {
        var position = ParameterTable.Get(ParameterTable.Ring(ring, RingPart.Position));
        var spread = ParameterTable.Get(ParameterTable.Ring(ring, RingPart.Spread));
        Console.Write($"  {ring.ToString().ToUpperInvariant()} {position.Format(values[position.Index])} / {(values[spread.Index] > 0f ? "+" : "")}{spread.Format(values[spread.Index])}");
    }

    Console.WriteLine();
    Console.WriteLine(string.Create(inv, $"Depth : pitch {map.FmDepth:0.00}, level {map.AmDepth:0.00}"));
    Console.WriteLine("Voice     x     y   pitch                      delay     cutoff  hears    pan");
    for (var v = 0; v < ParameterTable.VoiceCount; v++)
    {
        var sounds = scale.Quantize(note + map.Semitones[v], root);
        var pitch = $"{NoteName(sounds)} ({(sounds - note).ToString("+0.##;-0.##;0", inv)} st)";
        var delay = map.DelaySeconds[v] < 1f ? (map.DelaySeconds[v] * 1000f).ToString("0.0", inv) + " ms" : map.DelaySeconds[v].ToString("0.00", inv) + " s";
        var cutoff = map.CutoffHz[v] >= 1000f ? (map.CutoffHz[v] / 1000f).ToString("0.00", inv) + " kHz" : map.CutoffHz[v].ToString("0", inv) + " Hz";
        var x = values[(int)ParameterTable.Voice(v, VoiceAxis.X)];
        var y = values[(int)ParameterTable.Voice(v, VoiceAxis.Y)];
        Console.WriteLine(string.Create(inv, $"  {v + 1}    {x:0.00}  {y:0.00}   {pitch,-25} {delay,9} {cutoff,10}  {map.Source[v] + 1,5}  {map.Pan[v],5:+0.00;-0.00;0.00}"));
    }
}

// A raised-cosine ramp at each end of the file: a key held to the end, or a tail longer than the
// file, would otherwise be cut off square.
static void Fade(float[] l, float[] r, int frames)
{
    frames = Math.Min(frames, l.Length / 2);
    for (var i = 0; i < frames; i++)
    {
        var gain = (float)(0.5 - 0.5 * Math.Cos(Math.PI * (i + 0.5) / frames));
        var j = l.Length - 1 - i;
        l[i] *= gain;
        r[i] *= gain;
        l[j] *= gain;
        r[j] *= gain;
    }
}

static void Analyze(float[] l, float[] r, int sampleRate)
{
    var peak = 0f;
    var step = 0f;
    double sumSq = 0, sumL = 0, sumR = 0, sumStep = 0, sumMid = 0, sumSide = 0;
    var finite = true;
    for (var i = 0; i < l.Length; i++)
    {
        float a = MathF.Abs(l[i]), b = MathF.Abs(r[i]);
        if (a > peak)
            peak = a;

        if (b > peak)
            peak = b;

        sumSq += (double)l[i] * l[i] + (double)r[i] * r[i];
        sumL += l[i];
        sumR += r[i];
        var mid = 0.5 * (l[i] + r[i]);
        var side = 0.5 * (l[i] - r[i]);
        sumMid += mid * mid;
        sumSide += side * side;
        if (i > 0)
        {
            double dl = l[i] - l[i - 1], dr = r[i] - r[i - 1];
            sumStep += dl * dl + dr * dr;
            step = MathF.Max(step, MathF.Max(MathF.Abs((float)dl), MathF.Abs((float)dr)));
        }

        if (!float.IsFinite(l[i]) || !float.IsFinite(r[i]))
            finite = false;
    }

    var frames = Math.Max(1, l.Length);
    var rms = Math.Sqrt(sumSq / (2.0 * frames));
    Console.WriteLine(FormattableString.Invariant($"Stats : peak={peak:F4}  rms={rms:F5}  dc={sumL / frames:+0.00000;-0.00000;0.00000}/{sumR / frames:+0.00000;-0.00000;0.00000}  finite={finite}"));

    // Four numbers for what the ear would notice first. Bright: the frequency of the sine that
    // moves as much from sample to sample as this sound does at its level. Motion: how far the
    // level strays, counted in tenths of a second. Width: how much of the sound differs between
    // the channels (0 = mono, 1 = as much side as middle). Step: the largest move from one
    // sample to the next - a click shows up here as a step the steady sound never makes.
    var ratio = sumSq > 0 ? Math.Sqrt(sumStep / sumSq) : 0.0;
    var bright = sampleRate / Math.PI * Math.Asin(Math.Min(1.0, 0.5 * ratio));
    var width = sumMid > 0 ? Math.Sqrt(sumSide / sumMid) : 0.0;
    Console.WriteLine(FormattableString.Invariant($"Tone  : bright={bright:0} Hz  motion={LevelMotionDb(l, r, sampleRate / 10):0.00} dB  width={width:0.00}  step={step:0.0000}"));

    var win = sampleRate;
    Console.Write("Level : ");
    for (var start = 0; start < l.Length; start += win)
    {
        var end = Math.Min(start + win, l.Length);
        var s = 0.0;
        var c = 0;
        for (var i = start; i < end; i++)
        {
            s += (double)l[i] * l[i] + (double)r[i] * r[i];
            c += 2;
        }

        Console.Write(FormattableString.Invariant($"{(c > 0 ? Math.Sqrt(s / c) : 0):F3} "));
    }

    Console.WriteLine("(1 s RMS windows)");
}

// The standard deviation, in decibels, of the level measured over consecutive windows.
static double LevelMotionDb(float[] l, float[] r, int window)
{
    var levels = new List<double>();
    for (var start = 0; start + window <= l.Length; start += window)
    {
        var s = 0.0;
        for (var i = start; i < start + window; i++)
            s += (double)l[i] * l[i] + (double)r[i] * r[i];

        levels.Add(10.0 * Math.Log10(s / (2.0 * window) + 1e-12));
    }

    // The first and the last window hold the file's fades.
    if (levels.Count < 4)
        return 0.0;

    levels.RemoveAt(levels.Count - 1);
    levels.RemoveAt(0);
    var mean = levels.Average();

    return Math.Sqrt(levels.Sum(x => (x - mean) * (x - mean)) / levels.Count);
}

/// <summary>One <c>--ramp</c>: a parameter moved in a straight line between two times of the file.</summary>
internal sealed class Ramp(double from, double to, ParamInfo info, float target)
{
    public double From { get; } = from;
    public double To { get; } = to;
    public ParamInfo Info { get; } = info;
    public float Target { get; } = target;

    public int First { get; set; }
    public int Last { get; set; }
    public float Start { get; set; }
    public bool Started { get; set; }
    public bool Done { get; set; }
}
