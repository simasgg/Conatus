using Conatus.Dsp.Envelopes;
using Conatus.Dsp.Shared;
using Conatus.Engine;
using Conatus.Engine.Parameters;
using Conatus.Engine.Playing;
using Conatus.Engine.Scales;
using Xunit.Abstractions;

namespace Conatus.Tests;

/// <summary>
/// The engine played: silence until a key goes down, the envelope on what the voices sound, Hold
/// keeping the gate open with or without a key, every voice in tune with the scale - measured in
/// the audio, voice by voice - the played note, the bend and A4 moving them, tied notes gliding
/// and struck ones not. All of it is heard with the reverb out of the way: at a mix of nothing
/// the chain behind the envelope passes the sound bit for bit, and what is measured is the voices
/// and the envelope alone.
/// </summary>
public class PlayingTests(ITestOutputHelper output)
{
    private const int SampleRate = 48000;
    private const int Tick = ConatusEngine.ControlInterval;

    private static ConatusEngine Dry()
    {
        var engine = new ConatusEngine();
        engine.Parameters.Set(ParamId.ReverbMix, 0f);

        return engine;
    }

    private static ConatusEngine Make(int sampleRate = SampleRate, ulong seed = 1)
    {
        var engine = Dry();
        engine.Prepare(sampleRate, 512);
        engine.Reset(seed);

        return engine;
    }

    private static (float[] left, float[] right) Render(ConatusEngine engine, double seconds, int sampleRate = SampleRate)
    {
        var n = (int)Math.Round(seconds * sampleRate);
        var l = new float[n];
        var r = new float[n];
        for (var pos = 0; pos < n; pos += 512)
            engine.Process(l, r, pos, Math.Min(512, n - pos));

        return (l, r);
    }

    private static double Rms(float[] x, int from = 0)
    {
        var sum = 0.0;
        for (var i = from; i < x.Length; i++)
            sum += (double)x[i] * x[i];

        return Math.Sqrt(sum / Math.Max(1, x.Length - from));
    }

    private static Scale Named(string name) => Scale.BuiltIn.Single(s => s.Name == name);

    private static void Select(ConatusEngine engine, string scale, int root = 0) => SelectScale(engine.Parameters, scale, root);

    private static void SelectScale(ParameterBank bank, string scale, int root)
    {
        bank.Set(ParamId.Scale, ParameterTable.Scales.ToList().IndexOf(scale));
        bank.Set(ParamId.ScaleRoot, root);
    }

    /// <summary>
    /// Puts one voice alone in the left channel and the other seven in the right, with nothing
    /// modulating anything: the left channel is then that voice's plain wave, whose pitch can be
    /// read off its zero crossings. Only where the markers stand from left to right is changed;
    /// the pitch ring reads the field from bottom to top, so the chord stays what it was.
    /// </summary>
    private static void Solo(ParameterBank bank, int voice)
    {
        bank.Set(ParamId.DepthPosition, 0f);
        bank.Set(ParamId.DepthSpread, 0f);
        bank.Set(ParamId.WidthPosition, 0f);
        bank.Set(ParamId.WidthSpread, 1f);
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
            bank.Set(ParameterTable.Voice(v, VoiceAxis.X), v == voice ? 0f : 1f);
    }

    /// <summary>
    /// The pitch of a steady wave as a MIDI note number: the whole cycles between its first and
    /// its last upward zero crossing, each placed between two samples, over the time they take.
    /// </summary>
    private static double MeasuredNote(float[] x, int from, int sampleRate, float a4 = Tuning.DefaultA4Hz)
    {
        var first = double.NaN;
        var last = double.NaN;
        var cycles = -1;
        for (var i = from + 1; i < x.Length; i++)
        {
            if (!(x[i - 1] < 0f && x[i] >= 0f))
                continue;

            last = i - 1 + x[i - 1] / (double)(x[i - 1] - x[i]);
            if (double.IsNaN(first))
                first = last;

            cycles++;
        }

        Assert.True(cycles > 8, $"only {cycles} cycles to measure");
        var hz = cycles * sampleRate / (last - first);

        return Tuning.A4 + 12.0 * Math.Log2(hz / a4);
    }

    [Fact]
    public void Without_A_Key_It_Is_Silent()
    {
        var engine = Make();
        var (l, r) = Render(engine, 0.5);

        Assert.All(l, s => Assert.Equal(0f, s));
        Assert.All(r, s => Assert.Equal(0f, s));
        Assert.Equal(0f, engine.EnvelopeLevel);
        Assert.Equal(ConatusEngine.DefaultNote, engine.Note);
    }

    [Fact]
    public void A_Key_Opens_The_Envelope_And_Letting_It_Go_Closes_It()
    {
        var engine = Make();
        engine.Parameters.Set(ParamId.Attack, 0.01f);
        engine.Parameters.Set(ParamId.Decay, 0.05f);
        engine.Parameters.Set(ParamId.Sustain, 0.5f);
        engine.Parameters.Set(ParamId.Release, 0.1f);

        engine.Midi.NoteOn(60, 100);
        var (held, _) = Render(engine, 0.5);
        Assert.True(Rms(held, SampleRate * 4 / 10) > 0.02, "a held key should sound");
        Assert.Equal(0.5f, engine.EnvelopeLevel);
        Assert.Equal(60, engine.Note);

        engine.Midi.NoteOff(60);
        var (let, _) = Render(engine, 0.5);
        Assert.True(Rms(let[..(SampleRate / 100)]) > 0.01, "the release starts from the sound that was there");
        Assert.All(let[(SampleRate * 4 / 10)..], s => Assert.Equal(0f, s));
        Assert.Equal(0f, engine.EnvelopeLevel);
        Assert.Equal(60, engine.Note);
    }

    [Fact]
    public void What_Is_Heard_Is_The_Voices_Times_The_Envelope_Sample_For_Sample()
    {
        const float attack = 0.05f, decay = 0.1f, sustain = 0.4f, release = 0.2f;
        const int total = SampleRate;
        const int letGo = Tick * 800;

        // The voices do not know about the envelope, so a second engine that drones at full
        // level from the same seed gives them bare. Its own attack is over in a millisecond.
        var bare = Dry();
        bare.Parameters.Set(ParamId.Hold, true);
        bare.Parameters.Set(ParamId.Sustain, 1f);
        bare.Parameters.Set(ParamId.Attack, 0.001f);
        bare.Prepare(SampleRate, 512);
        bare.Reset(3);
        var (voicesL, voicesR) = Render(bare, 1);

        var engine = Dry();
        engine.Parameters.Set(ParamId.Attack, attack);
        engine.Parameters.Set(ParamId.Decay, decay);
        engine.Parameters.Set(ParamId.Sustain, sustain);
        engine.Parameters.Set(ParamId.Release, release);
        engine.Midi.NoteOn(ConatusEngine.DefaultNote, 100);
        engine.Prepare(SampleRate, 512);
        engine.Reset(3);
        var l = new float[total];
        var r = new float[total];
        engine.Process(l, r, 0, letGo);
        engine.Midi.NoteOff(ConatusEngine.DefaultNote);
        engine.Process(l, r, letGo, total - letGo);

        // The key goes down on the first sample and up on a tick, so the envelope by itself,
        // given the same gate, is the same gain on every sample.
        var envelope = new Adsr();
        envelope.Prepare(SampleRate);
        envelope.SetTimes(attack, decay, sustain, release);
        envelope.Reset();
        envelope.SetGate(true);
        var peak = 0f;
        for (var i = 0; i < total; i++)
        {
            if (i == letGo)
                envelope.SetGate(false);

            var gain = envelope.Next();
            peak = MathF.Max(peak, gain);
            if (i < 100)
                continue;

            Assert.True(l[i] == voicesL[i] * gain && r[i] == voicesR[i] * gain, $"sample {i}: {l[i]}, {r[i]} is not {voicesL[i]}, {voicesR[i]} times {gain}");
        }

        Assert.Equal(1f, peak);
        Assert.True(envelope.IsIdle);
        Assert.True(Rms(voicesL, SampleRate / 2) > 0.05);
    }

    [Fact]
    public void With_Hold_On_A_Released_Note_Keeps_Sounding()
    {
        var engine = Make();
        engine.Parameters.Set(ParamId.Hold, true);
        engine.Midi.NoteOn(60, 100);
        Render(engine, 0.3);
        engine.Midi.NoteOff(60);

        // Long after the release time has passed, the note is where it was.
        var (l, _) = Render(engine, 5);
        Assert.True(Rms(l, SampleRate * 4) > 0.03, $"the held note should still sound, level {Rms(l, SampleRate * 4)}");
        Assert.Equal(engine.Parameters.Get(ParamId.Sustain), engine.EnvelopeLevel);
        Assert.Equal(60, engine.Note);

        // Hold off with no key down: the release, and then silence.
        engine.Parameters.Set(ParamId.Hold, false);
        var (after, _) = Render(engine, 4);
        Assert.True(Rms(after[..(SampleRate / 10)]) > 0.02);
        Assert.All(after[(SampleRate * 7 / 2)..], s => Assert.Equal(0f, s));
    }

    [Fact]
    public void Without_Hold_The_Same_Note_Dies_Away()
    {
        var engine = Make();
        engine.Midi.NoteOn(60, 100);
        Render(engine, 0.3);
        engine.Midi.NoteOff(60);

        var (l, _) = Render(engine, 5);
        Assert.All(l[(SampleRate * 4)..], s => Assert.Equal(0f, s));
    }

    [Fact]
    public void Hold_Needs_No_Key_And_A_Key_Needs_No_Hold()
    {
        // Hold by itself opens the gate, on the note the instrument starts on.
        var engine = Make();
        engine.Parameters.Set(ParamId.Hold, true);
        var (drone, _) = Render(engine, 1);
        Assert.True(Rms(drone, SampleRate / 2) > 0.03);
        Assert.Equal(ConatusEngine.DefaultNote, engine.Note);

        // A key pressed and let go under Hold only moves the drone. Hold off while another key
        // is down changes nothing; that key let go is the end of the sound.
        engine.Midi.NoteOn(55, 100);
        Render(engine, 0.5);
        engine.Midi.NoteOff(55);
        engine.Midi.NoteOn(52, 100);
        engine.Parameters.Set(ParamId.Hold, false);
        var (keyed, _) = Render(engine, 3);
        Assert.True(Rms(keyed, SampleRate * 2) > 0.03);
        Assert.Equal(52, engine.Note);

        engine.Midi.NoteOff(52);
        var (after, _) = Render(engine, 4);
        Assert.All(after[(SampleRate * 7 / 2)..], s => Assert.Equal(0f, s));
    }

    [Fact]
    public void A_Tied_Note_Leaves_The_Envelope_Alone_And_A_Struck_One_Starts_It_Again()
    {
        var engine = Make();
        engine.Parameters.Set(ParamId.Attack, 0.02f);
        engine.Parameters.Set(ParamId.Decay, 0.05f);
        engine.Parameters.Set(ParamId.Sustain, 0.5f);
        engine.Midi.NoteOn(60, 100);
        Render(engine, 0.5);
        Assert.Equal(0.5f, engine.EnvelopeLevel);

        // The envelope's level at every tick of the next tenth of a second.
        float[] Levels()
        {
            var levels = new float[SampleRate / 10 / Tick];
            var l = new float[Tick];
            var r = new float[Tick];
            for (var i = 0; i < levels.Length; i++)
            {
                engine.Process(l, r, 0, Tick);
                levels[i] = engine.EnvelopeLevel;
            }

            return levels;
        }

        // Pressed while the first key is down, and the first then let go: one unbroken note.
        engine.Midi.NoteOn(64, 100);
        engine.Midi.NoteOff(60);
        Assert.All(Levels(), level => Assert.Equal(0.5f, level));

        // Let go and struck again before the engine has looked: a new note, from the level
        // the old one was at up to full, and back down to the sustain level.
        engine.Midi.NoteOff(64);
        engine.Midi.NoteOn(67, 100);
        var struck = Levels();
        Assert.Equal(0.5f, struck[0]);
        Assert.Equal(1f, struck.Max(), 0.05f);
        for (var i = 1; i < struck.Length; i++)
            Assert.True(MathF.Abs(struck[i] - struck[i - 1]) < 0.05f, $"the envelope stepped from {struck[i - 1]} to {struck[i]}");

        Render(engine, 0.5);
        Assert.Equal(0.5f, engine.EnvelopeLevel);

        // Under Hold a struck key is tied to the drone: no new attack.
        engine.Parameters.Set(ParamId.Hold, true);
        engine.Midi.NoteOff(67);
        Render(engine, 0.1);
        engine.Midi.NoteOn(72, 100);
        Assert.All(Levels(), level => Assert.Equal(0.5f, level));
    }

    [Fact]
    public void Every_Voice_Is_Tuned_Within_A_Cent_Of_A_Pitch_Of_The_Scale()
    {
        // Every scale of the list, the last of them read from a file, in every root, on rolled
        // patches and notes all over the keyboard: what the engine tunes each voice to.
        var engine = Make();
        engine.Parameters.Set(ParamId.Glide, 0f);
        engine.UserScale = ScalaParser.Parse("Thirteen to the twelfth\n13\n146.304\n292.608\n438.913\n585.217\n731.521\n877.825\n1024.130\n1170.434\n1316.738\n1463.042\n1609.347\n1755.651\n3/1\n");
        var l = new float[Tick];
        var r = new float[Tick];
        var worst = 0.0;
        var count = 0;
        for (var index = 0; index < ParameterTable.Scales.Count; index++)
        {
            for (var root = 0; root < 12; root++)
            {
                for (var trial = 0; trial < 4; trial++)
                {
                    var note = 24 + (index * 31 + root * 17 + trial * 23) % 72;
                    Randomizer.Randomize(engine.Parameters, (ulong)(1 + index * 100 + root * 7 + trial));
                    engine.Parameters.Set(ParamId.Scale, index);
                    engine.Parameters.Set(ParamId.ScaleRoot, root);
                    engine.Midi.NoteOn(note, 100);
                    engine.Process(l, r, 0, Tick);
                    engine.Midi.NoteOff(note);

                    var scale = engine.ActiveScale;
                    for (var v = 0; v < ParameterTable.VoiceCount; v++)
                    {
                        var pitch = engine.VoicePitch(v);
                        var cents = 100.0 * Math.Abs(pitch - ScaleTests.Nearest(scale, root, pitch));
                        worst = Math.Max(worst, cents);
                        count++;
                        Assert.True(cents < 1.0, $"{scale.Name} in {root}, note {note}: voice {v + 1} at {pitch} is {cents:0.000} cents off the scale");
                    }
                }
            }
        }

        output.WriteLine($"{count} voices, the worst {worst:0.0000} cents off its scale");
        Assert.Equal("Thirteen to the twelfth", engine.ActiveScale.Name);
    }

    [Theory]
    [InlineData("Chromatic", 0)]
    [InlineData("Dorian", 2)]
    [InlineData("Just Major", 0)]
    [InlineData("Just Minor", 9)]
    [InlineData("Pelog", 5)]
    [InlineData("Slendro", 7)]
    [InlineData("User", 3)]
    public void Each_Voice_Of_A_Chord_Sounds_Within_A_Cent_Of_A_Pitch_Of_The_Scale(string scaleName, int root)
    {
        // Measured in the audio: each voice in turn alone in the left channel, a chord spread
        // over two octaves, and the pitch read off the wave itself.
        var worst = 0.0;
        for (var voice = 0; voice < ParameterTable.VoiceCount; voice++)
        {
            var engine = Dry();
            engine.UserScale = ScalaParser.Parse("! meanquar.scl\n1/4-comma meantone scale\n12\n76.04900\n193.15686\n310.26471\n5/4\n503.42157\n579.47057\n696.57843\n25/16\n889.73529\n1006.84314\n1082.89214\n2/1\n");
            var bank = engine.Parameters;
            SelectScale(bank, scaleName, root);
            bank.Set(ParamId.PitchPosition, 0.4f);
            bank.Set(ParamId.PitchSpread, 0.5f);
            Solo(bank, voice);
            engine.Midi.NoteOn(50, 100);
            engine.Prepare(SampleRate, 512);

            var (l, _) = Render(engine, 1.5);
            Assert.True(Rms(l, SampleRate / 2) > 0.02, $"voice {voice + 1} should sound in the left channel");

            var scale = engine.ActiveScale;
            var measured = MeasuredNote(l, SampleRate / 2, SampleRate);
            var cents = 100.0 * Math.Abs(measured - ScaleTests.Nearest(scale, root, measured));
            worst = Math.Max(worst, cents);
            Assert.True(cents < 1.0, $"{scale.Name} in {root}: voice {voice + 1} sounds at {measured:0.0000}, {cents:0.000} cents off the scale");

            // And it is the pitch the engine says it tuned the voice to.
            Assert.Equal(engine.VoicePitch(voice), measured, 0.01);
        }

        output.WriteLine($"{scaleName} in {root}: the worst voice sounds {worst:0.0000} cents off its scale");
    }

    [Theory]
    [InlineData(44100, 57, 440f, 220.0)]
    [InlineData(48000, 57, 440f, 220.0)]
    [InlineData(96000, 57, 440f, 220.0)]
    [InlineData(48000, 69, 440f, 440.0)]
    [InlineData(48000, 33, 440f, 55.0)]
    [InlineData(48000, 57, 432f, 216.0)]
    [InlineData(44100, 81, 466f, 932.0)]
    public void The_Played_Note_And_A4_Say_Where_A_Voice_Sounds(int sampleRate, int note, float a4, double expectedHz)
    {
        // No spread on the pitch ring: every voice is on the played note itself.
        var engine = Dry();
        var bank = engine.Parameters;
        bank.Set(ParamId.PitchSpread, 0f);
        bank.Set(ParamId.TuningA4, a4);
        Solo(bank, 0);
        engine.Midi.NoteOn(note, 100);
        engine.Prepare(sampleRate, 512);

        var (l, _) = Render(engine, 1.5, sampleRate);
        var measured = MeasuredNote(l, sampleRate / 2, sampleRate);
        var expected = Tuning.A4 + 12.0 * Math.Log2(expectedHz / Tuning.DefaultA4Hz);
        Assert.True(Math.Abs(measured - expected) < 0.01, $"note {note} with A4 at {a4} Hz sounds {100.0 * (measured - expected):0.000} cents from {expectedHz} Hz");
        Assert.Equal((float)note, engine.VoicePitch(0));
    }

    [Theory]
    [InlineData(16383, 2, 2.0 * 8191 / 8192)]
    [InlineData(0, 2, -2.0)]
    [InlineData(0, 12, -12.0)]
    [InlineData(12288, 7, 3.5)]
    [InlineData(16383, 0, 0.0)]
    public void The_Bend_Moves_Every_Voice_By_Its_Range(int bend, int range, double semitones)
    {
        // On a scale with wide steps, so a bend the scale swallowed would show as no bend at all.
        var engine = Dry();
        var bank = engine.Parameters;
        SelectScale(bank, "Slendro", 0);
        bank.Set(ParamId.PitchSpread, 0f);
        bank.Set(ParamId.BendRange, range);
        Solo(bank, 0);
        engine.Midi.NoteOn(60, 100);
        engine.Prepare(SampleRate, 512);
        Render(engine, 0.2);
        Assert.Equal(60f, engine.VoicePitch(0));

        engine.Midi.PitchBend(bend);
        var (l, _) = Render(engine, 1.5);
        for (var v = 0; v < ParameterTable.VoiceCount; v++)
            Assert.Equal(60.0 + semitones, engine.VoicePitch(v), 1e-4);

        Assert.Equal(60.0 + semitones, MeasuredNote(l, SampleRate / 2, SampleRate), 0.01);
    }

    [Fact]
    public void A_Tied_Note_Is_Glided_To_And_A_Struck_One_Is_Not()
    {
        const float glide = 0.2f;
        var engine = Dry();
        var bank = engine.Parameters;
        bank.Set(ParamId.PitchSpread, 0f);
        bank.Set(ParamId.Glide, glide);
        Solo(bank, 0);
        engine.Midi.NoteOn(48, 100);
        engine.Prepare(SampleRate, 512);
        Render(engine, 0.1);
        Assert.Equal(48f, engine.VoicePitch(0));

        // An octave up, tied: halfway there after half the glide time, there after all of it.
        engine.Midi.NoteOn(60, 100);
        Render(engine, glide / 2);
        Assert.Equal(54f, engine.VoicePitch(0), 0.15f);
        Render(engine, glide / 2 + 0.01);
        Assert.Equal(60f, engine.VoicePitch(0));

        // The newer key let go: the older one comes back, and that is tied as well.
        engine.Midi.NoteOff(60);
        Render(engine, glide / 2);
        Assert.Equal(54f, engine.VoicePitch(0), 0.15f);
        Render(engine, glide);
        Assert.Equal(48f, engine.VoicePitch(0));

        // Every key up, and then a key two octaves away: it starts on its pitch. The wave is
        // at the new pitch from its first cycles on, not sliding up to it.
        engine.Midi.NoteOff(48);
        Render(engine, 0.05);
        engine.Midi.NoteOn(72, 100);
        var (l, _) = Render(engine, 0.03);
        Assert.Equal(72f, engine.VoicePitch(0));
        Assert.Equal(72.0, MeasuredNote(l, SampleRate / 500, SampleRate), 0.05);

        // Under Hold there is no such thing as a struck key: the drone is glided.
        bank.Set(ParamId.Hold, true);
        engine.Midi.NoteOff(72);
        Render(engine, 0.1);
        engine.Midi.NoteOn(60, 100);
        Render(engine, glide / 2);
        Assert.Equal(66f, engine.VoicePitch(0), 0.15f);
    }

    [Theory]
    [InlineData(1UL, 67)]
    [InlineData(2UL, 36)]
    [InlineData(3UL, 84)]
    public void A_Note_Struck_Into_The_Last_Ones_Release_Does_Not_Click(ulong seed, int note)
    {
        // The pitch jumps and the attack starts again while the old note is still loud. A click
        // would be a step from one sample to the next that the sound itself never makes; the
        // largest step of the held chord, before and after, is the measure.
        static float LargestStep(float[] l, float[] r, int from, int to)
        {
            var step = 0f;
            for (var i = Math.Max(1, from); i < to; i++)
                step = MathF.Max(step, MathF.Max(MathF.Abs(l[i] - l[i - 1]), MathF.Abs(r[i] - r[i - 1])));

            return step;
        }

        var engine = Dry();
        Randomizer.Randomize(engine.Parameters, seed, RandomizeScope.Rings);
        Randomizer.Randomize(engine.Parameters, seed, RandomizeScope.Field);
        engine.Parameters.Set(ParamId.Sustain, 1f);
        engine.Midi.NoteOn(48, 100);
        engine.Prepare(SampleRate, 512);
        engine.Reset(seed);
        var (beforeL, beforeR) = Render(engine, 1);

        engine.Midi.NoteOff(48);
        Render(engine, 0.1);
        engine.Midi.NoteOn(note, 100);
        var (l, r) = Render(engine, 2);

        var steady = MathF.Max(LargestStep(beforeL, beforeR, SampleRate / 2, SampleRate), LargestStep(l, r, SampleRate, 2 * SampleRate));
        var struck = LargestStep(l, r, 0, SampleRate / 20);
        output.WriteLine($"seed {seed}, note {note}: the largest step is {struck:0.0000} at the strike, {steady:0.0000} in the held sound");
        Assert.True(struck <= steady * 1.25f, $"a step of {struck} at the strike, where the held sound makes {steady}");
    }

    [Fact]
    public void With_No_Glide_Time_A_Tied_Note_Starts_On_Its_Pitch_Too()
    {
        var engine = Dry();
        var bank = engine.Parameters;
        bank.Set(ParamId.PitchSpread, 0f);
        bank.Set(ParamId.Glide, 0f);
        Solo(bank, 0);
        engine.Midi.NoteOn(48, 100);
        engine.Prepare(SampleRate, 512);
        Render(engine, 0.3);

        engine.Midi.NoteOn(72, 100);
        var (l, _) = Render(engine, 0.03);
        Assert.Equal(72f, engine.VoicePitch(0));
        Assert.Equal(72.0, MeasuredNote(l, SampleRate / 500, SampleRate), 0.05);
    }

    [Fact]
    public void The_Last_Scale_Of_The_List_Is_The_One_That_Was_Given()
    {
        var engine = Dry();
        var bank = engine.Parameters;
        bank.Set(ParamId.PitchSpread, 0f);
        Select(engine, "User");
        engine.Midi.NoteOn(62, 100);
        engine.Prepare(SampleRate, 512);

        // None given: the keyboard as it is.
        Render(engine, 0.01);
        Assert.Same(Scale.Chromatic, engine.ActiveScale);
        Assert.Equal(62f, engine.VoicePitch(0));

        // Given while it plays: followed from the next tick on.
        var five = new Scale("Five equal steps", [240f, 480f, 720f, 960f]);
        engine.UserScale = five;
        Render(engine, 0.01);
        Assert.Same(five, engine.ActiveScale);
        Assert.Equal(62.4f, engine.VoicePitch(0), 1e-4f);

        engine.UserScale = null;
        Render(engine, 0.01);
        Assert.Equal(62f, engine.VoicePitch(0));

        Select(engine, "Slendro");
        Assert.Same(Named("Slendro"), engine.ActiveScale);
    }

    [Fact]
    public void The_Scale_Its_Root_And_A4_Are_Heard()
    {
        float[] Sound(Action<ParameterBank>? set)
        {
            var engine = Dry();
            Select(engine, "Major");
            set?.Invoke(engine.Parameters);
            engine.Midi.NoteOn(49, 100);
            engine.Prepare(SampleRate, 512);

            return Render(engine, 1).left;
        }

        (string What, Action<ParameterBank> Set)[] changes =
        [
            ("the scale", bank => SelectScale(bank, "Pelog", 0)),
            ("the root", bank => bank.Set(ParamId.ScaleRoot, 1)),
            ("A4", bank => bank.Set(ParamId.TuningA4, 446f)),
        ];

        var plain = Sound(null);
        foreach (var (what, set) in changes)
        {
            var changed = Sound(set);
            var difference = new float[SampleRate / 2];
            for (var i = 0; i < difference.Length; i++)
                difference[i] = changed[SampleRate / 2 + i] - plain[SampleRate / 2 + i];

            Assert.True(Rms(difference) > 0.01, $"{what} changed the render by only {Rms(difference)}");
        }
    }

    [Fact]
    public void Reset_Leaves_The_Keys_Where_The_Player_Has_Them()
    {
        var engine = Make();
        engine.Midi.NoteOn(64, 100);
        Render(engine, 0.5);
        Assert.True(engine.EnvelopeLevel > 0.5f);

        // The envelope starts again from silence, on the key that is still down.
        engine.Reset(2);
        Assert.Equal(0f, engine.EnvelopeLevel);
        Assert.Equal(64, engine.Note);
        var (l, _) = Render(engine, 0.5);
        Assert.Equal(0f, l[0], 0.01f);
        Assert.True(Rms(l, SampleRate / 4) > 0.02);
        Assert.Equal(engine.Parameters.Get(ParamId.Sustain), engine.EnvelopeLevel, 1e-3f);
    }
}
