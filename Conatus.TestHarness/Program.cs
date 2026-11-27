using System.Diagnostics;
using System.Globalization;
using Conatus.Dsp.Voices;
using Conatus.Engine;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;
using Conatus.TestHarness;

// Offline render harness: the engine -> WAV, no GUI, no DAW.
//   Usage: Conatus.TestHarness [options]
//     --seconds <n>        length to render (default 10)
//     --rate <hz>          sample rate (default 48000)
//     --block <n>          block size the render is cut into (default 512)
//     --seed <n>           roll the rings and the markers from this seed, and start the voices
//                          from it; without it the init patch is rendered
//     --set <Name=Value>   override one parameter (enum name or display name; repeatable). A bare
//                          number is the stored value ("Voice3X=0.9", "Attack=0.02", "Volume=-6");
//                          anything else is read as the panel shows it ("Attack=20 ms",
//                          "PitchSpread=25 %", "Scale=Dorian"). Applied after a --seed roll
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
    else if (Is(a, "--orbit") && hasValue)
        orbit = double.Parse(args[++i], CultureInfo.InvariantCulture);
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

var engine = new ConatusEngine { Pick = pick, Tap = tap };
var bank = engine.Parameters;
if (seed is { } rolled)
    Randomizer.Randomize(bank, rolled);

foreach (var (info, value) in overrides)
{
    bank.Set(info.Id, value);
    Console.WriteLine($"Set   : {info.Name} = {info.Format(bank.Get(info.Id))}");
}

engine.Prepare(sampleRate, block);
if (seed is { } start)
    engine.Reset(start);

PrintPatch(bank, pick, tap, seed);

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
for (var pos = 0; pos < total;)
{
    for (; next < changes.Count && (int)(changes[next].Seconds * sampleRate) <= pos; next++)
    {
        var (at, info, value) = changes[next];
        bank.Set(info.Id, value);
        Console.WriteLine(FormattableString.Invariant($"At {at,5:0.00} s: {info.Name} = {info.Format(bank.Get(info.Id))}"));
    }

    // A block ends where the next change begins, so a change lands on its sample in any block size.
    var length = Math.Min(block, total - pos);
    if (next < changes.Count)
        length = Math.Min(length, (int)(changes[next].Seconds * sampleRate) - pos);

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
    pos += length;
}

clock.Stop();
Fade(left, right, (int)(fadeMs * sampleRate / 1000.0));
Analyze(left, right, sampleRate);

new WavFile { SampleRate = sampleRate, Left = left, Right = right }.Write(outputPath);
var rendered = seconds + preroll;
Console.WriteLine(FormattableString.Invariant($"Speed : {rendered:0.#} s in {clock.Elapsed.TotalSeconds:0.00} s ({rendered / Math.Max(1e-9, clock.Elapsed.TotalSeconds):0}x real time)"));
Console.WriteLine($"Output: {outputPath}  ({total} frames @ {sampleRate} Hz, {seconds.ToString("0.#", CultureInfo.InvariantCulture)} s)");
return 0;

static bool Is(string arg, string name) => arg.Equals(name, StringComparison.OrdinalIgnoreCase);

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

// The patch as the mapper reads it at the start of the render: the six rings, then what each voice gets from them.
static void PrintPatch(ParameterBank bank, PickMode pick, ModulationTap tap, ulong? seed)
{
    var inv = CultureInfo.InvariantCulture;
    var values = new float[bank.Count];
    bank.CopyTo(values);
    var map = new VoiceMap();
    RingMapper.Map(values, pick, map);

    Console.WriteLine($"Patch : {(seed is { } s ? $"seed {s}" : "init")}, pick {pick.ToString().ToLowerInvariant()}, tap {tap.ToString().ToLowerInvariant()}");
    Console.Write("Rings :");
    foreach (var ring in Enum.GetValues<RingId>())
    {
        var position = ParameterTable.Get(ParameterTable.Ring(ring, RingPart.Position));
        var spread = ParameterTable.Get(ParameterTable.Ring(ring, RingPart.Spread));
        Console.Write($"  {ring.ToString().ToUpperInvariant()} {position.Format(values[position.Index])} / {(values[spread.Index] > 0f ? "+" : "")}{spread.Format(values[spread.Index])}");
    }

    Console.WriteLine();
    Console.WriteLine(string.Create(inv, $"Depth : pitch {map.FmDepth:0.00}, level {map.AmDepth:0.00}"));
    Console.WriteLine("Voice     x     y   pitch          delay     cutoff  hears    pan");
    for (var v = 0; v < ParameterTable.VoiceCount; v++)
    {
        var note = (int)ConatusEngine.VoiceNote(map.Semitones[v]);
        var name = $"{ParameterTable.RootNotes[(note % 12 + 12) % 12]}{note / 12 - 1}";
        var offset = note - (int)ConatusEngine.HeldNote;
        var pitch = $"{name} ({offset.ToString("+0;-0;0", inv)} st)";
        var delay = map.DelaySeconds[v] < 1f ? (map.DelaySeconds[v] * 1000f).ToString("0.0", inv) + " ms" : map.DelaySeconds[v].ToString("0.00", inv) + " s";
        var cutoff = map.CutoffHz[v] >= 1000f ? (map.CutoffHz[v] / 1000f).ToString("0.00", inv) + " kHz" : map.CutoffHz[v].ToString("0", inv) + " Hz";
        var x = values[(int)ParameterTable.Voice(v, VoiceAxis.X)];
        var y = values[(int)ParameterTable.Voice(v, VoiceAxis.Y)];
        Console.WriteLine(string.Create(inv, $"  {v + 1}    {x:0.00}  {y:0.00}   {pitch,-13} {delay,9} {cutoff,10}  {map.Source[v] + 1,5}  {map.Pan[v],5:+0.00;-0.00;0.00}"));
    }
}

// A raised-cosine ramp at each end of the file; the engine has no envelope of its own yet.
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
