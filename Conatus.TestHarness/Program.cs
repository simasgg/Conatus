using System.Diagnostics;
using System.Globalization;
using Conatus.Engine;
using Conatus.Engine.Parameters;
using Conatus.TestHarness;

// Offline render harness: the engine -> WAV, no GUI, no DAW.
//   Usage: Conatus.TestHarness [options]
//     --seconds <n>        length to render (default 10)
//     --rate <hz>          sample rate (default 48000)
//     --block <n>          block size the render is cut into (default 512)
//     --set <Name=Value>   override one parameter (enum name or display name; repeatable). A bare
//                          number is the stored value ("Voice3X=0.9", "Attack=0.02", "Volume=-6");
//                          anything else is read as the panel shows it ("Attack=20 ms",
//                          "PitchSpread=25 %", "Scale=Dorian")
//     --at <seconds> <Name=Value>  change a parameter at that time into the file (repeatable)
//     --preroll <seconds>  let the engine run this long before the file starts, so the delay
//                          lines are full and no voice enters late (default 1)
//     --fade <ms>          fade the file in and out over this long, so its edges do not tick
//                          (default 10; 0 = none)
//     --out <path>         output file (default ./conatus_out.wav, 24-bit stereo)
//     --dump-params        print the parameter table and exit
var seconds = 10.0;
var sampleRate = 48000;
var block = 512;
var preroll = 1.0;
var fadeMs = 10.0;
var outputPath = Path.GetFullPath("conatus_out.wav");
var overrides = new List<(ParamInfo Info, float Value)>();
var changes = new List<(double Seconds, ParamInfo Info, float Value)>();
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

var engine = new ConatusEngine();
var bank = engine.Parameters;
foreach (var (info, value) in overrides)
{
    bank.Set(info.Id, value);
    Console.WriteLine($"Set   : {info.Name} = {info.Format(bank.Get(info.Id))}");
}

engine.Prepare(sampleRate, block);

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
    double sumSq = 0, sumL = 0, sumR = 0;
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
        if (!float.IsFinite(l[i]) || !float.IsFinite(r[i]))
            finite = false;
    }

    var frames = Math.Max(1, l.Length);
    var rms = Math.Sqrt(sumSq / (2.0 * frames));
    Console.WriteLine(FormattableString.Invariant($"Stats : peak={peak:F4}  rms={rms:F5}  dc={sumL / frames:+0.00000;-0.00000;0.00000}/{sumR / frames:+0.00000;-0.00000;0.00000}  finite={finite}"));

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
