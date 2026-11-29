using Conatus.Dsp.Voices;
using Conatus.Engine;
using Conatus.Engine.Mapping;
using Conatus.Engine.Parameters;
using Conatus.Engine.Presets;
using Conatus.Engine.Scales;

namespace Conatus.Tests;

/// <summary>
/// A patch taken out and put back: what a preset holds and what it leaves to the player, the
/// JSON it travels as, what a file may lack or carry too much of, what is refused before it can
/// change anything, the folders presets live in, and the journey from one patch to another.
/// </summary>
public class PresetTests : IDisposable
{
    private const int SampleRate = 48000;

    private readonly string folder = Path.Combine(Path.GetTempPath(), "conatus-presets-" + Guid.NewGuid().ToString("N"));

    public PresetTests() => Directory.CreateDirectory(folder);

    public void Dispose()
    {
        try
        {
            Directory.Delete(folder, true);
        }
        catch (IOException)
        {
            // A file still held by a scanner is left for the system's own cleanup.
        }
    }

    private static ConatusEngine Make()
    {
        var engine = new ConatusEngine();
        engine.Prepare(SampleRate, 512);
        engine.Reset(1);

        return engine;
    }

    private static (float[] left, float[] right) Render(ConatusEngine engine, double seconds)
    {
        var n = (int)Math.Round(seconds * SampleRate);
        var l = new float[n];
        var r = new float[n];
        for (var pos = 0; pos < n; pos += 512)
            engine.Process(l, r, pos, Math.Min(512, n - pos));

        return (l, r);
    }

    private static float[] Values(ConatusEngine engine)
    {
        var values = new float[ParameterTable.Count];
        engine.Parameters.CopyTo(values);

        return values;
    }

    private static void Save(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        PresetIo.Save(new PresetState { Name = name }, Path.Combine(folder, name + PresetIo.Extension));
    }

    [Fact]
    public void A_Patch_Survives_The_Json_Round_Trip_And_Is_The_Same_Render()
    {
        // A rolled patch with everything else a preset holds set away from its default.
        var source = Make();
        Randomizer.Randomize(source, 5);
        var bank = source.Parameters;
        bank.Set(ParamId.Scale, ParameterTable.Scales.Count - 1);
        bank.Set(ParamId.ScaleRoot, 7);
        bank.Set(ParamId.TuningA4, 432f);
        bank.Set(ParamId.Hold, true);
        bank.Set(ParamId.BendRange, 7);
        bank.Set(ParamId.EqLow, -3.5f);
        bank.Set(ParamId.Volume, -4f);
        bank.Set(ParamId.RandomizeSeed, 4321);
        bank.Set(ParamId.WheelTarget, (int)ParamId.ReverbMix + 1);
        source.Locks[(int)ParamId.PitchPosition] = true;
        source.Locks[(int)ParamId.ReverbMix] = true;
        source.UserScale = ScalaParser.Parse("Fifths\n2\n 3/2\n 2/1\n");
        source.Reset(5);

        var captured = source.CapturePreset("Round trip", "Everything a preset holds.");
        var json = PresetIo.Serialize(captured);
        var loaded = PresetIo.Deserialize(json);

        Assert.Equal(PresetState.CurrentVersion, loaded.Version);
        Assert.Equal("Round trip", loaded.Name);
        Assert.Equal("Everything a preset holds.", loaded.Description);
        Assert.Equal(5UL, loaded.Seed);
        Assert.Equal(ParameterTable.All.Count(info => info.Kind != ParamKind.Trigger), loaded.Parameters.Count);
        Assert.Equal(new[] { "PitchPosition", "ReverbMix" }, loaded.Locked);
        Assert.Equal("Fifths", loaded.UserScale!.Name);
        Assert.Equal(1200f, loaded.UserScale.PeriodCents);

        var target = Make();
        target.ApplyPreset(loaded);

        Assert.Equal(Values(source), Values(target));
        Assert.Equal(source.Locks, target.Locks);
        Assert.Equal(5UL, target.Seed);
        Assert.Equal("Fifths", target.UserScale!.Name);
        Assert.Equal(source.UserScale!.DegreesCents, target.UserScale.DegreesCents);
        Assert.Equal(701.955f, target.UserScale.DegreesCents[1], 1e-2f);
        Assert.Same(target.UserScale, target.ActiveScale);

        // Taken out again it is the same text, and started again it is the same sound.
        Assert.Equal(json, PresetIo.Serialize(target.CapturePreset("Round trip", "Everything a preset holds.")));

        target.Reset();
        var (sourceLeft, sourceRight) = Render(source, 1);
        var (targetLeft, targetRight) = Render(target, 1);
        Assert.Equal(sourceLeft, targetLeft);
        Assert.Equal(sourceRight, targetRight);
        Assert.Contains(sourceLeft, s => s != 0f);
    }

    [Fact]
    public void Missing_Parameters_Take_Their_Defaults_And_Unknown_Ones_Are_Passed_Over()
    {
        var state = new PresetState();
        state.Parameters["Resonance"] = 0.75f;
        state.Parameters["NoSuchParameter"] = 42f;
        state.Locked.Add("NoSuchParameter");
        state.Locked.Add("Resonance");

        var engine = Make();
        Randomizer.Randomize(engine, 9);
        engine.Parameters.Set(ParamId.Hold, true);
        engine.UserScale = Scale.BuiltIn[3];
        engine.Locks[(int)ParamId.Attack] = true;
        engine.ApplyPreset(state);

        var defaults = ParameterTable.CreateDefaults();
        foreach (var info in ParameterTable.All)
            Assert.Equal(info.Id == ParamId.Resonance ? 0.75f : defaults[info.Index], engine.Parameters.Get(info.Id));

        Assert.Null(engine.UserScale);
        Assert.Equal(1UL, engine.Seed);
        Assert.Equal(1, engine.Locks.Count(locked => locked));
        Assert.True(engine.Locks[(int)ParamId.Resonance]);
    }

    [Fact]
    public void A_Value_Outside_Its_Range_Lands_On_The_End_Of_It()
    {
        var state = PresetIo.Deserialize("{\"Parameters\": {\"Resonance\": 7, \"ReverbLean\": -30, \"Scale\": 400, \"Hold\": 0.6, \"Attack\": 0}}");
        var engine = Make();
        engine.ApplyPreset(state);

        Assert.Equal(1f, engine.Parameters.Get(ParamId.Resonance));
        Assert.Equal(-1f, engine.Parameters.Get(ParamId.ReverbLean));
        Assert.Equal(ParameterTable.Scales.Count - 1, engine.Parameters.GetInt(ParamId.Scale));
        Assert.True(engine.Parameters.GetBool(ParamId.Hold));
        Assert.Equal(0.001f, engine.Parameters.Get(ParamId.Attack));
    }

    [Fact]
    public void The_Momentary_Parameters_Are_Not_Part_Of_A_Patch()
    {
        var engine = Make();
        var captured = engine.CapturePreset("plain");
        Assert.DoesNotContain("Randomize", captured.Parameters.Keys);
        Assert.DoesNotContain("DriftRestart", captured.Parameters.Keys);
        Assert.Contains("RandomizeSeed", captured.Parameters.Keys);

        // A file that names one all the same does not fire it.
        captured.Parameters["Randomize"] = 1f;
        engine.ApplyPreset(captured);
        Render(engine, 0.01);
        Assert.Equal(0f, engine.Parameters.Get(ParamId.Randomize));
        Assert.False(engine.ConsumeRandomizeRequest());
    }

    [Fact]
    public void A_Preset_Leaves_The_Keys_And_The_Setup_To_The_Player()
    {
        var engine = new ConatusEngine { Pick = PickMode.Stepped, Tap = ModulationTap.Oscillator, LimiterOn = false };
        engine.Prepare(SampleRate, 512);
        engine.Midi.NoteOn(62, 100);
        engine.Midi.PitchBend(12000);
        Render(engine, 0.05);

        engine.ApplyPreset(new PresetState { Seed = 77 });
        Render(engine, 0.05);

        Assert.Equal(62, engine.Note);
        Assert.Equal(1, engine.Midi.HeldCount);
        Assert.True(engine.Midi.Bend > 0f);
        Assert.True(engine.EnvelopeLevel > 0f);
        Assert.Equal(PickMode.Stepped, engine.Pick);
        Assert.Equal(ModulationTap.Oscillator, engine.Tap);
        Assert.False(engine.LimiterOn);
        Assert.Equal(77UL, engine.Seed);
    }

    [Fact]
    public void Files_Save_Load_And_Scan()
    {
        var engine = Make();
        var pathBeta = Path.Combine(folder, "Beta" + PresetIo.Extension);
        var pathAlpha = Path.Combine(folder, "Alpha" + PresetIo.Extension);
        var pathDeep = Path.Combine(folder, "Drone", "Low", "Gamma" + PresetIo.Extension);
        PresetIo.Save(engine.CapturePreset("Beta"), pathBeta);
        PresetIo.Save(engine.CapturePreset(""), pathAlpha);
        PresetIo.Save(engine.CapturePreset("Gamma"), pathDeep);
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "not a preset");

        var found = PresetIo.Scan(folder);
        Assert.Equal(new[] { "Alpha", "Beta", "Gamma" }, found.Select(preset => preset.Name));
        Assert.Equal(new[] { "", "", "Drone/Low" }, found.Select(preset => preset.Family));
        Assert.Equal(pathDeep, found[2].Path);

        // A preset with no name in it is called after its file; one with a name keeps it.
        Assert.Equal("Alpha", PresetIo.Load(pathAlpha).Name);
        Assert.Equal("Beta", PresetIo.Load(pathBeta).Name);
        Assert.Empty(PresetIo.Scan(Path.Combine(folder, "missing")));
        Assert.ThrowsAny<IOException>(() => PresetIo.Load(Path.Combine(folder, "missing" + PresetIo.Extension)));
    }

    [Fact]
    public void A_Newer_Version_Is_Refused_And_A_File_With_None_Is_Read_As_The_First()
    {
        var refused = Assert.Throws<FormatException>(() => PresetIo.Deserialize("{\"Version\": 99}"));
        Assert.Contains("99", refused.Message);

        var old = PresetIo.Deserialize("{\"Name\": \"ancient\", \"Parameters\": {\"Resonance\": 0.25}}");
        Assert.Equal(1, old.Version);
        Assert.Equal("ancient", old.Name);
        Assert.Equal(0.25f, old.Parameters["Resonance"]);
        Assert.Equal(1UL, old.Seed);
        Assert.Empty(old.Locked);
        Assert.Null(old.UserScale);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("[1, 2, 3]")]
    [InlineData("\"a string\"")]
    [InlineData("{\"Parameters\": 5}")]
    [InlineData("{\"Parameters\": {\"Resonance\": \"loud\"}}")]
    [InlineData("{\"Version\": \"one\"}")]
    [InlineData("{\"Seed\": -1}")]
    [InlineData("{\"Locked\": \"all of them\"}")]
    [InlineData("{\"UserScale\": {\"Name\": \"flat\", \"DegreesCents\": [100], \"PeriodCents\": 0}}")]
    [InlineData("{\"UserScale\": {\"DegreesCents\": \"none\"}}")]
    [InlineData("{\"Name\": \"cut off\", \"Parameters\": {\"Resonance\": 0.5")]
    public void An_Unreadable_Preset_Is_Refused_Whole(string text)
    {
        Assert.Throws<FormatException>(() => PresetIo.Deserialize(text));

        // As a file it is the same refusal, and the engine it was meant for is as it was.
        var path = Path.Combine(folder, "broken" + PresetIo.Extension);
        File.WriteAllText(path, text);
        var engine = Make();
        Randomizer.Randomize(engine, 3);
        var before = Values(engine);
        var version = engine.SnapshotVersion;

        Assert.Throws<FormatException>(() => engine.ApplyPreset(PresetIo.Load(path)));

        Assert.Equal(before, Values(engine));
        Assert.Equal(version, engine.SnapshotVersion);
    }

    [Fact]
    public void A_Scale_That_Cannot_Be_One_Stops_The_Patch_Before_It_Changes_Anything()
    {
        // Built in code, past the reader's own check.
        var state = new PresetState { UserScale = new ScaleState { Name = "broken", DegreesCents = [200f], PeriodCents = -5f } };
        state.Parameters["Resonance"] = 0.9f;

        var engine = Make();
        Randomizer.Randomize(engine, 3);
        var before = Values(engine);

        Assert.ThrowsAny<ArgumentException>(() => engine.ApplyPreset(state));
        Assert.ThrowsAny<ArgumentException>(() => engine.Morph(state, 1f));

        Assert.Equal(before, Values(engine));
        Assert.False(engine.IsMorphing);
    }

    [Fact]
    public void Fields_Written_As_Nothing_Read_As_None()
    {
        var state = PresetIo.Deserialize("{\"Version\": 1, \"Name\": null, \"Description\": null, \"Parameters\": null, \"Locked\": null, \"UserScale\": null}");
        Assert.Equal("", state.Name);
        Assert.Empty(state.Parameters);
        Assert.Empty(state.Locked);

        var scaled = PresetIo.Deserialize("{\"UserScale\": {\"Name\": null, \"DegreesCents\": null, \"PeriodCents\": 1200}}");
        var engine = Make();
        engine.ApplyPreset(scaled);
        Assert.Equal(new[] { 0f }, engine.UserScale!.DegreesCents);

        // Written out, a patch with no scale and no description has no such fields at all.
        var json = PresetIo.Serialize(Make().CapturePreset("plain"));
        Assert.DoesNotContain("UserScale", json);
        Assert.DoesNotContain("Description", json);
        Assert.Contains("\"Version\": 1", json);
    }

    [Fact]
    public void The_Factory_Bank_Is_Found_Up_The_Tree_From_Where_A_Plugin_Sits()
    {
        var factory = Path.Combine(folder, "content", "presets");
        Save(factory, "Alpha");
        var deploy = Path.Combine(folder, "Conatus.Vst3", "bin", "x64", "Debug", "net10.0-windows", "deploy");
        Directory.CreateDirectory(deploy);

        var library = new PresetLibrary(deploy);

        Assert.Equal(Path.Combine(folder, "content"), library.ContentFolder);
        Assert.Equal(factory, library.FactoryFolder);
        Assert.Contains(library.Factory, preset => preset.Name == "Alpha");
        Assert.True(library.IsFactory(library.Factory[0].Path));
        Assert.False(library.IsFactory(Path.Combine(library.UserFolder, "Mine" + PresetIo.Extension)));
        Assert.EndsWith(Path.Combine("Conatus", "Presets"), library.UserFolder);
        Assert.Equal(Path.Combine(factory, "Alpha" + PresetIo.Extension), PresetLibrary.Resolve("Alpha", deploy));
        Assert.Equal(0, library.IndexOf(Path.Combine(factory, "alpha" + PresetIo.Extension)));
        Assert.Equal(-1, library.IndexOf(null));
        Assert.Null(library.Find("No such preset, by any name"));
    }

    [Fact]
    public void Subfolders_Are_Families_Listed_After_The_Root_And_Found_By_Name()
    {
        var factory = Path.Combine(folder, "content", "presets");
        Save(factory, "Init");
        Save(Path.Combine(factory, "Pad"), "Velvet Field");
        Save(Path.Combine(factory, "Drone"), "Basalt");
        Save(Path.Combine(factory, "Drone"), "Ashfall");

        var library = new PresetLibrary(folder);

        Assert.Equal(new[] { "Init", "Ashfall", "Basalt", "Velvet Field" }, library.Factory.Select(preset => preset.Name));
        Assert.Equal(new[] { "", "Drone", "Drone", "Pad" }, library.Factory.Select(preset => preset.Family));
        Assert.Equal(Path.Combine(factory, "Pad", "Velvet Field" + PresetIo.Extension), library.Find("Velvet Field"));
        Assert.Equal(Path.Combine(factory, "Drone", "Basalt" + PresetIo.Extension), library.Find("drone/basalt"));
        Assert.Equal(Path.Combine(factory, "Drone", "Basalt" + PresetIo.Extension), library.Find(@"Drone\Basalt" + PresetIo.Extension));
        Assert.Null(library.Find("Pad/Basalt"));

        // A path that is a file is that file, whatever the banks hold.
        var loose = Path.Combine(folder, "Loose" + PresetIo.Extension);
        PresetIo.Save(new PresetState { Name = "Loose" }, loose);
        Assert.Equal(loose, library.Find(loose));
    }

    [Fact]
    public void Saving_Starts_In_The_Folder_Used_Last_Unless_That_Is_The_Factory_Bank()
    {
        var factory = Path.Combine(folder, "content", "presets");
        Save(Path.Combine(factory, "Drone"), "Basalt");
        var mine = Path.Combine(folder, "Mine");

        var library = new PresetLibrary(folder);

        Assert.Equal(library.UserFolder, library.SaveFolder(null));
        Assert.Equal(library.UserFolder, library.SaveFolder(factory));
        Assert.Equal(library.UserFolder, library.SaveFolder(Path.Combine(factory, "Drone")));
        Assert.Equal(mine, library.SaveFolder(mine));
    }

    [Fact]
    public void The_Factory_Init_Preset_Is_The_Parameter_Tables_Init_Patch()
    {
        // The bank that ships: found from where the tests run, up the tree.
        var library = new PresetLibrary();
        var path = library.Find("Init");
        Assert.True(path is not null, $"no Init preset in the factory bank ({library.FactoryFolder ?? "no factory bank found"})");
        Assert.True(library.IsFactory(path));

        var state = PresetIo.Load(path!);
        Assert.Equal("Init", state.Name);
        Assert.False(string.IsNullOrWhiteSpace(state.Description));
        Assert.Equal(1UL, state.Seed);
        Assert.Empty(state.Locked);
        Assert.Null(state.UserScale);
        foreach (var info in ParameterTable.All)
        {
            if (info.Kind == ParamKind.Trigger)
                Assert.DoesNotContain(info.Key, state.Parameters.Keys);
            else
                Assert.Equal(info.Default, state.Parameters[info.Key]);
        }

        Assert.Equal(ParameterTable.All.Count(info => info.Kind != ParamKind.Trigger), state.Parameters.Count);
    }

    [Fact]
    public void A_Morph_Glides_Each_Parameter_Along_Its_Own_Scale_And_Switches_The_Rest_Halfway()
    {
        var engine = Make();
        var target = engine.CapturePreset("target");
        target.Parameters["Attack"] = 0.5f;          // from 5 ms: a time, by equal ratios
        target.Parameters["PitchPosition"] = 0.9f;   // from 0.5: a ring, by equal steps
        target.Parameters["Scale"] = ParameterTable.Scales.Count - 1;
        target.Parameters["Hold"] = 1f;
        target.Parameters["BendRange"] = 12f;
        target.UserScale = new ScaleState { Name = "Fifths", DegreesCents = [701.955f], PeriodCents = 1200f };

        engine.Morph(target, 1f);
        Assert.True(engine.IsMorphing);
        Assert.Equal(0f, engine.MorphProgress);

        // A quarter of the way: a quarter of the ratio, a quarter of the distance, no switch yet.
        Render(engine, 0.25);
        Assert.InRange(engine.MorphProgress, 0.24f, 0.26f);
        Assert.InRange(engine.Parameters.Get(ParamId.Attack), 0.005f * MathF.Pow(100f, 0.24f), 0.005f * MathF.Pow(100f, 0.26f));
        Assert.InRange(engine.Parameters.Get(ParamId.PitchPosition), 0.596f, 0.604f);
        Assert.Equal(0, engine.Parameters.GetInt(ParamId.Scale));
        Assert.False(engine.Parameters.GetBool(ParamId.Hold));
        Assert.Equal(2, engine.Parameters.GetInt(ParamId.BendRange));
        Assert.Null(engine.UserScale);

        // Past the middle: the switches have gone over, and the target's own scale with them.
        Render(engine, 0.35);
        Assert.True(engine.IsMorphing);
        Assert.Equal(ParameterTable.Scales.Count - 1, engine.Parameters.GetInt(ParamId.Scale));
        Assert.True(engine.Parameters.GetBool(ParamId.Hold));
        Assert.Equal(12, engine.Parameters.GetInt(ParamId.BendRange));
        Assert.Equal("Fifths", engine.UserScale!.Name);
        Assert.InRange(engine.Parameters.Get(ParamId.Attack), 0.005f * MathF.Pow(100f, 0.59f), 0.005f * MathF.Pow(100f, 0.61f));

        // Arrived: on the target's values exactly, and done.
        Render(engine, 0.45);
        Assert.False(engine.IsMorphing);
        Assert.Equal(1f, engine.MorphProgress);
        foreach (var info in ParameterTable.All)
        {
            if (info.Kind != ParamKind.Trigger)
                Assert.Equal(target.Parameters[info.Key], engine.Parameters.Get(info.Id));
        }
    }

    [Fact]
    public void What_Is_The_Same_In_Both_Patches_Stays_The_Players_During_A_Morph()
    {
        var engine = Make();
        var target = engine.CapturePreset("target");
        target.Parameters["PitchPosition"] = 0.2f;

        engine.Morph(target, 0.5f);
        Render(engine, 0.1);
        engine.Parameters.Set(ParamId.Resonance, 0.9f);
        engine.Parameters.Set(ParamId.Voice3X, 0.11f);
        engine.Parameters.Set(ParamId.PitchPosition, 0.99f);
        Render(engine, 0.6);

        // The one that travels is the morph's; the ones that do not were never touched by it.
        Assert.False(engine.IsMorphing);
        Assert.Equal(0.2f, engine.Parameters.Get(ParamId.PitchPosition));
        Assert.Equal(0.9f, engine.Parameters.Get(ParamId.Resonance));
        Assert.Equal(0.11f, engine.Parameters.Get(ParamId.Voice3X));
    }

    [Fact]
    public void A_Morph_Begun_Over_A_Running_One_Takes_Its_Own_Time_And_A_Stopped_One_Stays_Put()
    {
        var engine = Make();
        var first = engine.CapturePreset("first");
        first.Parameters["FilterPosition"] = 0.2f;   // from 0.7
        engine.Morph(first, 1f);
        Render(engine, 0.9);
        Assert.InRange(engine.MorphProgress, 0.88f, 0.92f);

        // A second one from where the first has got to: its clock starts at nothing.
        var second = engine.CapturePreset("second");
        second.Parameters["FilterPosition"] = 1f;
        var from = engine.Parameters.Get(ParamId.FilterPosition);
        Assert.InRange(from, 0.24f, 0.26f);
        engine.Morph(second, 1f);
        Assert.Equal(0f, engine.MorphProgress);
        Render(engine, 0.5);
        Assert.True(engine.IsMorphing);
        Assert.InRange(engine.Parameters.Get(ParamId.FilterPosition), from + (1f - from) * 0.48f, from + (1f - from) * 0.52f);

        engine.CancelMorph();
        Assert.False(engine.IsMorphing);
        Assert.Equal(1f, engine.MorphProgress);
        var stopped = engine.Parameters.Get(ParamId.FilterPosition);
        Render(engine, 0.3);
        Assert.Equal(stopped, engine.Parameters.Get(ParamId.FilterPosition));

        // One begun right after a stop is not swallowed by it.
        engine.CancelMorph();
        engine.Morph(second, 0.2f);
        Render(engine, 0.4);
        Assert.False(engine.IsMorphing);
        Assert.Equal(1f, engine.Parameters.Get(ParamId.FilterPosition));
    }

    [Fact]
    public void A_Preset_Applied_During_A_Morph_Ends_The_Morph()
    {
        var engine = Make();
        var far = engine.CapturePreset("far");
        far.Parameters["FilterPosition"] = 0.1f;
        far.Parameters["ReverbMix"] = 1f;
        engine.Morph(far, 5f);
        Render(engine, 1);
        Assert.NotEqual(0.7f, engine.Parameters.Get(ParamId.FilterPosition));

        engine.ApplyPreset(new PresetState());
        Assert.False(engine.IsMorphing);
        Render(engine, 1);

        Assert.Equal(ParameterTable.CreateDefaults(), Values(engine));
    }

    [Fact]
    public void The_Snapshot_Version_Moves_When_The_Whole_Patch_Is_Replaced_And_Not_For_An_Edit()
    {
        var engine = Make();
        var version = engine.SnapshotVersion;

        engine.Parameters.Set(ParamId.Volume, -6f);
        Render(engine, 0.05);
        Assert.Equal(version, engine.SnapshotVersion);

        engine.ApplyPreset(engine.CapturePreset("again"));
        Assert.NotEqual(version, version = engine.SnapshotVersion);

        Randomizer.Randomize(engine, 3, RandomizeScope.Sound, 0.5f);
        Assert.NotEqual(version, version = engine.SnapshotVersion);

        var target = engine.CapturePreset("target");
        target.Parameters["ReverbSize"] = 0.1f;
        engine.Morph(target, 0.1f);
        Assert.NotEqual(version, version = engine.SnapshotVersion);
        Render(engine, 0.3);
        Assert.False(engine.IsMorphing);
        Assert.NotEqual(version, version = engine.SnapshotVersion);

        engine.CancelMorph();
        Assert.Equal(version, engine.SnapshotVersion);
        engine.Morph(target, 10f);
        version = engine.SnapshotVersion;
        engine.CancelMorph();
        Assert.NotEqual(version, engine.SnapshotVersion);
    }
}
