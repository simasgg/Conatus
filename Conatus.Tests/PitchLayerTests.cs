using Conatus.Engine.Parameters;
using Conatus.Engine.Playing;
using Conatus.Engine.Scales;

namespace Conatus.Tests;

/// <summary>
/// Where the voices are tuned: always on a pitch of the scale, the played note moving the whole
/// chord; a tied note glided to in a straight line that takes the glide time and brings all
/// eight voices in together; any other note jumped to; and the bend on top of it all.
/// </summary>
public class PitchLayerTests
{
    private const int VoiceCount = ParameterTable.VoiceCount;

    // A control tick at 48 kHz.
    private const float Tick = 32f / 48000f;

    private static readonly float[] Chord = [-7.3f, -2.1f, 0f, 3.6f, 5.2f, 9.9f, 14.4f, 20.7f];

    private static Scale Named(string name) => Scale.BuiltIn.Single(s => s.Name == name);

    private static float[] Pitches(PitchLayer layer) => Enumerable.Range(0, VoiceCount).Select(layer.Pitch).ToArray();

    [Fact]
    public void Every_Voice_Is_Within_A_Cent_Of_A_Pitch_Of_The_Scale()
    {
        // Every built-in scale and one that does not repeat at the octave, in every root, under
        // chords and notes drawn at random: wherever a voice lands, it is a pitch of the scale -
        // and the one nearest to the played note plus what the ring gave it.
        var scales = Scale.BuiltIn.Append(new Scale("Thirteen to the twelfth", Enumerable.Range(0, 13).Select(i => 146.3042f * i), 1901.955f)).ToArray();
        var random = new Random(3);
        var semitones = new float[VoiceCount];
        var layer = new PitchLayer();
        var worst = 0.0;
        foreach (var scale in scales)
        {
            for (var root = 0; root < 12; root++)
            {
                for (var trial = 0; trial < 40; trial++)
                {
                    var note = random.Next(128);
                    for (var v = 0; v < VoiceCount; v++)
                        semitones[v] = (float)(random.NextDouble() * 48.0 - 24.0);

                    layer.Tick(note, semitones, scale, root, false, 0f, Tick, 0f);
                    for (var v = 0; v < VoiceCount; v++)
                    {
                        var pitch = layer.Pitch(v);
                        var cents = 100.0 * Math.Abs(pitch - ScaleTests.Nearest(scale, root, pitch));
                        worst = Math.Max(worst, cents);
                        Assert.True(cents < 1.0, $"{scale.Name} in {root}: voice {v + 1} at {pitch} is {cents:0.000} cents off the scale");

                        var wanted = note + (double)semitones[v];
                        var reach = Math.Abs(ScaleTests.Nearest(scale, root, wanted) - wanted);
                        Assert.True(Math.Abs(pitch - wanted) <= reach + 1e-3, $"{scale.Name} in {root}: voice {v + 1} went to {pitch} from {wanted}, past a nearer pitch");
                    }
                }
            }
        }

        Assert.True(worst < 0.01, $"the worst voice was {worst:0.0000} cents off");
    }

    [Fact]
    public void The_Played_Note_Moves_The_Whole_Chord()
    {
        var layer = new PitchLayer();
        layer.Tick(48f, Chord, Scale.Chromatic, 0, false, 0f, Tick, 0f);
        var low = Pitches(layer);
        Assert.Equal(new[] { 41f, 46f, 48f, 52f, 53f, 58f, 62f, 69f }, low);

        // On the chromatic scale a fifth up is a fifth up for every voice.
        layer.Tick(55f, Chord, Scale.Chromatic, 0, false, 0f, Tick, 0f);
        Assert.Equal(low.Select(p => p + 7f), Pitches(layer));

        // On a scale with gaps the chord is fitted to the scale again: its shape changes with the note.
        var pentatonic = Named("Pentatonic Minor");
        layer.Tick(48f, Chord, pentatonic, 0, false, 0f, Tick, 0f);
        var first = Pitches(layer);
        layer.Tick(50f, Chord, pentatonic, 0, false, 0f, Tick, 0f);
        var second = Pitches(layer);
        Assert.NotEqual(first.Select(p => p + 2f), second);
        Assert.All(second, p => Assert.Contains(((int)p % 12 + 12) % 12, new[] { 0, 3, 5, 7, 10 }));
    }

    [Fact]
    public void The_First_Note_And_A_Note_That_Is_Not_Tied_Are_Jumped_To()
    {
        var layer = new PitchLayer();
        Assert.True(layer.Tick(48f, Chord, Scale.Chromatic, 0, true, 1f, Tick, 0f), "the first note has nothing to glide from");
        Assert.False(layer.Gliding);
        Assert.Equal(48f, layer.Pitch(2));

        Assert.False(layer.Tick(48f, Chord, Scale.Chromatic, 0, false, 1f, Tick, 0f), "the same note again changes nothing");

        Assert.True(layer.Tick(60f, Chord, Scale.Chromatic, 0, false, 1f, Tick, 0f));
        Assert.False(layer.Gliding);
        Assert.Equal(60f, layer.Pitch(2));

        // Tied, but with no glide time: a jump as well.
        Assert.True(layer.Tick(55f, Chord, Scale.Chromatic, 0, true, 0f, Tick, 0f));
        Assert.Equal(55f, layer.Pitch(2));
    }

    [Theory]
    [InlineData(0.05f)]
    [InlineData(0.1f)]
    [InlineData(1f)]
    [InlineData(5f)]
    public void A_Tied_Note_Is_Glided_To_In_A_Straight_Line_That_Takes_The_Glide_Time(float glideSeconds)
    {
        var scale = Named("Just Major");
        var layer = new PitchLayer();
        layer.Tick(48f, Chord, scale, 0, false, glideSeconds, Tick, 0f);
        var from = Pitches(layer);

        // The tick the note arrives on, no voice has moved yet.
        Assert.False(layer.Tick(57f, Chord, scale, 0, true, glideSeconds, Tick, 0f));
        Assert.True(layer.Gliding);
        for (var v = 0; v < VoiceCount; v++)
            Assert.Equal(from[v], layer.Pitch(v), 1e-4f);

        var ticks = 0;
        var halfway = new float[VoiceCount];
        var last = Pitches(layer);
        while (layer.Gliding && ticks < 1_000_000)
        {
            layer.Tick(57f, Chord, scale, 0, true, glideSeconds, Tick, 0f);
            ticks++;
            if (ticks == (int)Math.Round(0.5 * glideSeconds / Tick))
                halfway = Pitches(layer);

            // Every voice moves toward its place by the same small step each tick.
            for (var v = 0; v < VoiceCount; v++)
                Assert.True(layer.Pitch(v) >= last[v] - 1e-4f);

            last = Pitches(layer);
        }

        // All eight arrive on the same tick, and that tick is the glide time away.
        Assert.Equal(glideSeconds, ticks * Tick, 0.05f * glideSeconds);
        var layerAtRest = new PitchLayer();
        layerAtRest.Tick(57f, Chord, scale, 0, false, 0f, Tick, 0f);
        var to = Pitches(layerAtRest);
        for (var v = 0; v < VoiceCount; v++)
        {
            Assert.Equal(to[v], layer.Pitch(v));
            Assert.Equal(0.5f * (from[v] + to[v]), halfway[v], 0.02f * MathF.Abs(to[v] - from[v]) + 1e-3f);
        }
    }

    [Fact]
    public void A_Note_Tied_Into_A_Glide_Starts_From_Where_The_Voices_Are()
    {
        var layer = new PitchLayer();
        layer.Tick(48f, Chord, Scale.Chromatic, 0, false, 0.2f, Tick, 0f);
        layer.Tick(60f, Chord, Scale.Chromatic, 0, true, 0.2f, Tick, 0f);
        for (var i = 0; i < 100; i++)
            layer.Tick(60f, Chord, Scale.Chromatic, 0, true, 0.2f, Tick, 0f);

        var midway = Pitches(layer);
        Assert.InRange(midway[2], 51f, 53f);

        layer.Tick(43f, Chord, Scale.Chromatic, 0, true, 0.2f, Tick, 0f);
        for (var v = 0; v < VoiceCount; v++)
            Assert.Equal(midway[v], layer.Pitch(v), 1e-4f);

        // And from there the whole glide time again, down to the new note: halfway after half of it.
        for (var i = 0; i < 150; i++)
            layer.Tick(43f, Chord, Scale.Chromatic, 0, true, 0.2f, Tick, 0f);

        Assert.InRange(layer.Pitch(2), 47f, 48f);
        for (var i = 0; i < 160; i++)
            layer.Tick(43f, Chord, Scale.Chromatic, 0, true, 0.2f, Tick, 0f);

        Assert.False(layer.Gliding);
        Assert.Equal(43f, layer.Pitch(2));
    }

    [Fact]
    public void A_Ring_That_Turns_During_A_Glide_Moves_Its_Voices_At_Once()
    {
        var layer = new PitchLayer();
        layer.Tick(48f, Chord, Scale.Chromatic, 0, false, 1f, Tick, 0f);
        layer.Tick(60f, Chord, Scale.Chromatic, 0, true, 1f, Tick, 0f);
        for (var i = 0; i < 10; i++)
            layer.Tick(60f, Chord, Scale.Chromatic, 0, true, 1f, Tick, 0f);

        // The same glide, but voice 3 is given five semitones more by the ring from here on.
        var moved = (float[])Chord.Clone();
        moved[2] += 5f;
        var before = Pitches(layer);
        layer.Tick(60f, moved, Scale.Chromatic, 0, true, 1f, Tick, 0f);
        var after = Pitches(layer);

        var step = 12f * Tick / 1f;
        for (var v = 0; v < VoiceCount; v++)
            Assert.Equal(before[v] + step + (v == 2 ? 5f : 0f), after[v], 1e-3f);

        Assert.True(layer.Gliding);
    }

    [Fact]
    public void The_Scale_And_Its_Root_Are_Followed_At_Once()
    {
        var layer = new PitchLayer();
        layer.Tick(61f, Chord, Scale.Chromatic, 0, false, 1f, Tick, 0f);
        Assert.Equal(61f, layer.Pitch(2));

        // No note was played, so nothing glides: the voices are simply on the new scale.
        Assert.False(layer.Tick(61f, Chord, Named("Major"), 0, true, 1f, Tick, 0f));
        Assert.False(layer.Gliding);
        Assert.Equal(62f, layer.Pitch(2));

        layer.Tick(61f, Chord, Named("Major"), 1, true, 1f, Tick, 0f);
        Assert.Equal(61f, layer.Pitch(2));
    }

    [Fact]
    public void The_Bend_Is_Added_After_The_Scale_The_Same_For_All_Eight()
    {
        var scale = Named("Pentatonic Major");
        var layer = new PitchLayer();
        layer.Tick(48f, Chord, scale, 0, false, 0f, Tick, 0f);
        var plain = Pitches(layer);

        // A third of a semitone: far less than a step of the scale, and all of it is heard.
        layer.Tick(48f, Chord, scale, 0, false, 0f, Tick, 0.33f);
        for (var v = 0; v < VoiceCount; v++)
            Assert.Equal(plain[v] + 0.33f, layer.Pitch(v), 1e-4f);

        layer.Tick(48f, Chord, scale, 0, false, 0f, Tick, -12f);
        for (var v = 0; v < VoiceCount; v++)
            Assert.Equal(plain[v] - 12f, layer.Pitch(v), 1e-4f);
    }

    [Fact]
    public void Reset_Forgets_The_Note_And_The_Glide()
    {
        var layer = new PitchLayer();
        layer.Tick(48f, Chord, Scale.Chromatic, 0, false, 1f, Tick, 0f);
        layer.Tick(60f, Chord, Scale.Chromatic, 0, true, 1f, Tick, 0f);
        Assert.True(layer.Gliding);

        layer.Reset();
        Assert.False(layer.Gliding);
        Assert.True(layer.Tick(60f, Chord, Scale.Chromatic, 0, true, 1f, Tick, 0f));
        Assert.Equal(60f, layer.Pitch(2));
    }

    [Fact]
    public void A_Tick_Does_Not_Allocate()
    {
        var scale = Named("Just Minor");
        var layer = new PitchLayer();
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 5000; i++)
                layer.Tick(40 + i / 50 % 30, Chord, scale, i % 12, (i & 64) == 0, 0.05f, Tick, 0.001f * (i % 100));

            if (pass == 1)
                Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }
    }
}
