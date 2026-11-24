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
//     --out <path>         output file (default ./conatus_out.wav, 24-bit stereo)
//     --dump-params        print the parameter table and exit
var seconds = 10.0;
var sampleRate = 48000;
var block = 512;
var outputPath = Path.GetFullPath("conatus_out.wav");
var overrides = new List<(string Name, string Value)>();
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
    else if (Is(a, "--out") && hasValue)
        outputPath = Path.GetFullPath(args[++i]);
    else if (Is(a, "--set") && hasValue)
    {
        var parts = args[++i].Split('=', 2);
        if (parts.Length != 2)
        {
            Console.WriteLine($"--set expects Name=Value, got '{args[i]}'.");
            return 1;
        }

        overrides.Add((parts[0].Trim(), parts[1].Trim()));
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

if (seconds <= 0 || sampleRate <= 0 || block <= 0)
{
    Console.WriteLine("--seconds, --rate and --block must be positive.");
    return 1;
}

var engine = new ConatusEngine();
var bank = engine.Parameters;
foreach (var (name, text) in overrides)
{
    var info = ParameterTable.Find(name);
    if (info is null)
    {
        Console.WriteLine($"Unknown parameter '{name}'. Use --dump-params to list them.");
        return 1;
    }

    if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && !ParameterText.TryParse(info, text, out value))
    {
        Console.WriteLine($"'{text}' is not a value for {info.Name} (for example {info.Format(info.Default)}).");
        return 1;
    }

    bank.Set(info.Id, value);
    Console.WriteLine($"Set   : {info.Name} = {info.Format(bank.Get(info.Id))}");
}

engine.Prepare(sampleRate, block);

var total = (int)(seconds * sampleRate);
var left = new float[total];
var right = new float[total];
for (var pos = 0; pos < total; pos += block)
    engine.Process(left, right, pos, Math.Min(block, total - pos));

Analyze(left, right, sampleRate);

new WavFile { SampleRate = sampleRate, Left = left, Right = right }.Write(outputPath);
Console.WriteLine($"Output: {outputPath}  ({total} frames @ {sampleRate} Hz, {seconds.ToString("0.#", CultureInfo.InvariantCulture)} s)");
return 0;

static bool Is(string arg, string name) => arg.Equals(name, StringComparison.OrdinalIgnoreCase);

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

static void Analyze(float[] l, float[] r, int sampleRate)
{
    var peak = 0f;
    double sumSq = 0;
    var finite = true;
    for (var i = 0; i < l.Length; i++)
    {
        float a = MathF.Abs(l[i]), b = MathF.Abs(r[i]);
        if (a > peak)
            peak = a;

        if (b > peak)
            peak = b;

        sumSq += (double)l[i] * l[i] + (double)r[i] * r[i];
        if (!float.IsFinite(l[i]) || !float.IsFinite(r[i]))
            finite = false;
    }

    var rms = Math.Sqrt(sumSq / (2.0 * Math.Max(1, l.Length)));
    Console.WriteLine(FormattableString.Invariant($"Stats : peak={peak:F4}  rms={rms:F5}  finite={finite}"));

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
