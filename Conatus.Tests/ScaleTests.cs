using Conatus.Engine.Parameters;
using Conatus.Engine.Scales;

namespace Conatus.Tests;

/// <summary>
/// The scales and what brings a pitch onto them: the built-in list is the parameter table's, the
/// pitch a scale gives is always one of its own and the nearest of them, in every root; and
/// Scala files are read into the scales they describe, or refused with a reason.
/// </summary>
public class ScaleTests
{
    private static Scale Named(string name) => Scale.BuiltIn.Single(s => s.Name == name);

    /// <summary>
    /// The scale's pitch nearest to a note, worked out the long way in double precision: every
    /// degree in every period that could be near it.
    /// </summary>
    internal static double Nearest(Scale scale, int root, double note)
    {
        var period = scale.PeriodCents / 100.0;
        var anchor = Scale.MiddleC + root;
        var around = Math.Floor((note - anchor) / period);
        var best = double.NaN;
        for (var k = around - 1; k <= around + 1; k++)
        {
            foreach (var degree in scale.DegreesCents)
            {
                var candidate = anchor + k * period + degree / 100.0;
                if (double.IsNaN(best) || Math.Abs(candidate - note) < Math.Abs(best - note))
                    best = candidate;
            }
        }

        return best;
    }

    [Fact]
    public void The_Built_In_Scales_Are_The_Parameter_Lists()
    {
        // The list's last entry is the scale read from a file.
        Assert.Equal(ParameterTable.Scales.Count - 1, Scale.BuiltIn.Count);
        for (var i = 0; i < Scale.BuiltIn.Count; i++)
            Assert.Equal(ParameterTable.Scales[i], Scale.BuiltIn[i].Name);

        Assert.Same(Scale.Chromatic, Scale.BuiltIn[0]);
    }

    [Fact]
    public void Every_Built_In_Scale_Starts_On_Its_Root_Rises_And_Repeats_At_The_Octave()
    {
        foreach (var scale in Scale.BuiltIn)
        {
            Assert.Equal(Scale.OctaveCents, scale.PeriodCents);
            Assert.Equal(0f, scale.DegreesCents[0]);
            for (var i = 1; i < scale.DegreesCents.Count; i++)
                Assert.True(scale.DegreesCents[i] > scale.DegreesCents[i - 1] && scale.DegreesCents[i] < scale.PeriodCents, $"{scale.Name}, degree {i}");
        }

        Assert.Equal(12, Scale.Chromatic.DegreesCents.Count);
        Assert.Equal(7, Named("Dorian").DegreesCents.Count);
        Assert.Equal(5, Named("Slendro").DegreesCents.Count);
        Assert.Equal(7, Named("Pelog").DegreesCents.Count);
    }

    [Fact]
    public void The_Chromatic_Scale_Brings_A_Pitch_Onto_The_Nearest_Semitone()
    {
        var chromatic = Scale.Chromatic;
        Assert.Equal(48f, chromatic.Quantize(48f, 0));
        Assert.Equal(48f, chromatic.Quantize(48.49f, 0));
        Assert.Equal(49f, chromatic.Quantize(48.5f, 0));
        Assert.Equal(47f, chromatic.Quantize(47.49f, 0));
        Assert.Equal(72f, chromatic.Quantize(72f, 0));
        Assert.Equal(24f, chromatic.Quantize(24.2f, 0));
        Assert.Equal(0f, chromatic.Quantize(-0.3f, 0));
        Assert.Equal(-5f, chromatic.Quantize(-5.2f, 0));
        Assert.Equal(127f, chromatic.Quantize(127.4f, 0));

        // Every semitone is in it wherever its root is.
        for (var root = 0; root < 12; root++)
            Assert.Equal(61f, chromatic.Quantize(61.3f, root));
    }

    [Fact]
    public void A_Scale_Gives_Its_Own_Nearest_Pitch_In_Every_Root()
    {
        foreach (var scale in Scale.BuiltIn)
        {
            for (var root = 0; root < 12; root++)
            {
                for (var note = -3f; note < 130f; note += 0.37f)
                {
                    var given = scale.Quantize(note, root);
                    var nearest = Nearest(scale, root, note);

                    // On a pitch of the scale to a hundredth of a cent - and the nearest one,
                    // unless the note lies midway between two, where either is as near.
                    Assert.True(Math.Abs(given - Nearest(scale, root, given)) < 1e-4, $"{scale.Name} in {root}: {note} -> {given} is not a pitch of the scale");
                    Assert.True(Math.Abs(Math.Abs(given - note) - Math.Abs(nearest - note)) < 1e-3, $"{scale.Name} in {root}: {note} -> {given}, but {nearest} is nearer");
                    Assert.Equal(given, scale.Quantize(given, root), 1e-4f);
                }
            }
        }
    }

    [Fact]
    public void A_Pitch_Midway_Between_Two_Goes_Up()
    {
        var major = Named("Major");
        Assert.Equal(62f, major.Quantize(61f, 0));     // C# lies between C and D
        Assert.Equal(60f, major.Quantize(60.99f, 0));
        Assert.Equal(72f, major.Quantize(71.5f, 0));   // the octave is a pitch of the scale too
    }

    [Fact]
    public void A_Mode_Has_Its_Own_Notes_In_Any_Root()
    {
        var major = Named("Major");
        Assert.Equal(65f, major.Quantize(65.4f, 0));
        Assert.Equal(72f, major.Quantize(72.4f, 0));
        Assert.Equal(59f, major.Quantize(59f, 0));     // the B below the root is in C major
        Assert.Equal(66f, major.Quantize(66.2f, 2));   // F# is in D major
        Assert.Equal(66f, major.Quantize(65f, 2));     // and F is not: midway between E and F#, it goes up

        var dorian = Named("Dorian");
        Assert.Equal(63f, dorian.Quantize(63.2f, 0));  // the minor third
        Assert.Equal(69f, dorian.Quantize(68.6f, 0));  // the major sixth

        var pentatonic = Named("Pentatonic Major");
        Assert.Equal(67f, pentatonic.Quantize(66.1f, 0));
        Assert.Equal(69f, pentatonic.Quantize(70f, 0));   // one away, where the octave is two away
    }

    [Fact]
    public void The_Just_Scales_Are_Made_Of_Pure_Intervals()
    {
        var major = Named("Just Major");
        Assert.Equal(386.314f, major.DegreesCents[2], 0.01f);   // 5/4
        Assert.Equal(701.955f, major.DegreesCents[4], 0.01f);   // 3/2
        Assert.Equal(63.8631f, major.Quantize(64f, 0), 1e-3f);
        Assert.Equal(67.0196f, major.Quantize(67f, 0), 1e-3f);
        Assert.Equal(55.0196f, major.Quantize(55f, 0), 1e-3f);

        var minor = Named("Just Minor");
        Assert.Equal(315.641f, minor.DegreesCents[2], 0.01f);   // 6/5
        Assert.Equal(813.686f, minor.DegreesCents[5], 0.01f);   // 8/5

        Assert.Equal(1200f, Scale.Ratio(2, 1));
    }

    [Fact]
    public void The_Gamelan_Scales_Are_Equal_Steps_Of_Their_Own()
    {
        var slendro = Named("Slendro");
        for (var i = 0; i < 5; i++)
            Assert.Equal(240f * i, slendro.DegreesCents[i], 1e-3f);

        // Seven of nine equal steps: two small steps, a large one, three small ones, a large one.
        var pelog = Named("Pelog");
        int[] steps = [0, 1, 2, 4, 5, 6, 7];
        for (var i = 0; i < steps.Length; i++)
            Assert.Equal(1200f * steps[i] / 9f, pelog.DegreesCents[i], 1e-3f);

        Assert.Equal(62.4f, slendro.Quantize(62f, 0), 1e-4f);
        Assert.Equal(61.3333f, pelog.Quantize(61f, 0), 1e-3f);
    }

    [Fact]
    public void A_Scale_Need_Not_Repeat_At_The_Octave()
    {
        // Thirteen equal steps to the twelfth: no octaves at all, and its root on middle C.
        const double step = 1901.955 / 13.0;
        var scale = new Scale("Thirteen to the twelfth", Enumerable.Range(0, 13).Select(i => (float)(step * i)), 1901.955f);
        Assert.Equal(13, scale.DegreesCents.Count);

        Assert.Equal(60f, scale.Quantize(60.2f, 0));
        Assert.Equal(60.0 + 19.01955, scale.Quantize(79f, 0), 1e-3);
        Assert.Equal(60.0 - 19.01955, scale.Quantize(41f, 0), 1e-3);
        Assert.Equal(60.0 + 7 * step / 100.0, scale.Quantize(70f, 0), 1e-3);
        Assert.Equal(62.0 + 7 * step / 100.0, scale.Quantize(72f, 2), 1e-3);
        for (var note = 0f; note < 128f; note += 0.61f)
            Assert.True(Math.Abs(scale.Quantize(note, 3) - Nearest(scale, 3, note)) < 1e-3);
    }

    [Fact]
    public void A_Scale_Is_Made_Of_What_Lies_Inside_Its_Period_Once_And_In_Order()
    {
        var scale = new Scale("Untidy", [700f, 0f, 200f, 700f, -50f, 1200f, 1500f, float.NaN, 400f]);
        Assert.Equal(new[] { 0f, 200f, 400f, 700f }, scale.DegreesCents);

        // Nothing but the root is a scale too: every note becomes the root in some octave.
        var rootOnly = new Scale("Root", []);
        Assert.Equal(new[] { 0f }, rootOnly.DegreesCents);
        Assert.Equal(62f, rootOnly.Quantize(65f, 2));
        Assert.Equal(74f, rootOnly.Quantize(68.5f, 2));

        Assert.Throws<ArgumentOutOfRangeException>(() => new Scale("No period", [100f], 0f));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Scale("No period", [100f], float.NaN));
    }

    [Fact]
    public void Bringing_A_Pitch_Onto_A_Scale_Does_Not_Allocate()
    {
        var scale = Named("Just Minor");
        var sum = 0f;
        for (var pass = 0; pass < 2; pass++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 10000; i++)
                sum += scale.Quantize(i * 0.0127f, i % 12);

            if (pass == 1)
                Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.True(float.IsFinite(sum));
    }

    [Fact]
    public void A_Scala_File_Of_Ratios_Is_The_Scale_It_Describes()
    {
        const string text = """
            ! ptolemy.scl
            !
            Intense diatonic syntonon
             7
            !
             9/8
             5/4
             4/3
             3/2
             5/3
             15/8
             2/1
            """;

        var scale = ScalaParser.Parse(text);
        Assert.Equal("Intense diatonic syntonon", scale.Name);
        Assert.Equal(1200f, scale.PeriodCents);

        // The same seven pitches as the built-in just major scale.
        var just = Named("Just Major");
        Assert.Equal(just.DegreesCents.Count, scale.DegreesCents.Count);
        for (var i = 0; i < just.DegreesCents.Count; i++)
            Assert.Equal(just.DegreesCents[i], scale.DegreesCents[i], 1e-3f);
    }

    [Fact]
    public void A_Scala_File_Of_Cents_Is_The_Scale_It_Describes()
    {
        var twelve = ScalaParser.Parse("Twelve equal\n12\n100.0\n200.0\n300.0\n400.0\n500.0\n600.0\n700.0\n800.0\n900.0\n1000.0\n1100.0\n1200.0\n");
        Assert.Equal(Scale.Chromatic.DegreesCents, twelve.DegreesCents);
        Assert.Equal(1200f, twelve.PeriodCents);

        // Quarter-comma meantone, as the Scala archive has it: cents and ratios in one file,
        // Windows line ends, and a name after each pitch.
        const string meantone = "! meanquar.scl\r\n!\r\n1/4-comma meantone scale\r\n 12\r\n!\r\n 76.04900 C#\r\n 193.15686 D\r\n 310.26471 Eb\r\n 5/4 E\r\n 503.42157\r\n 579.47057\r\n 696.57843\r\n 25/16\r\n 889.73529\r\n 1006.84314\r\n 1082.89214\r\n 2/1\r\n";
        var scale = ScalaParser.Parse(meantone);
        Assert.Equal("1/4-comma meantone scale", scale.Name);
        Assert.Equal(12, scale.DegreesCents.Count);
        Assert.Equal(76.049f, scale.DegreesCents[1], 1e-3f);
        Assert.Equal(386.314f, scale.DegreesCents[4], 0.01f);
        Assert.Equal(772.627f, scale.DegreesCents[8], 0.01f);
        Assert.Equal(1082.892f, scale.DegreesCents[11], 1e-3f);

        // Its fifth is five cents flat of the keyboard's, and that is where a G lands.
        Assert.Equal(66.9658f, scale.Quantize(67f, 0), 1e-3f);
    }

    [Fact]
    public void A_Scala_File_May_Repeat_Somewhere_Else_Than_The_Octave_And_May_Have_No_Name()
    {
        var scale = ScalaParser.Parse("! no description follows\n\n2\n 3/2 \n 3\n", "from the file name");
        Assert.Equal("from the file name", scale.Name);
        Assert.Equal(1901.955f, scale.PeriodCents, 0.01f);
        Assert.Equal(2, scale.DegreesCents.Count);
        Assert.Equal(701.955f, scale.DegreesCents[1], 0.01f);

        Assert.Equal("Scala", ScalaParser.Parse("\n0\n").Name);
        Assert.Equal(new[] { 0f }, ScalaParser.Parse("Only the root\n0\n").DegreesCents);
    }

    [Fact]
    public void A_Scala_File_Is_Read_From_Disk_And_Named_After_Itself_If_It_Says_Nothing()
    {
        var path = Path.Combine(Path.GetTempPath(), $"conatus-test-{Guid.NewGuid():N}.scl");
        try
        {
            File.WriteAllText(path, "! five equal steps\n\n5\n240.0\n480.0\n720.0\n960.0\n2/1\n");
            var scale = ScalaParser.ParseFile(path);

            Assert.Equal(Path.GetFileNameWithoutExtension(path), scale.Name);
            Assert.Equal(Named("Slendro").DegreesCents, scale.DegreesCents);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("only one line")]
    [InlineData("desc\nnot a number\n")]
    [InlineData("desc\n-1\n")]
    [InlineData("desc\n3\n100.0\n200.0\n")]
    [InlineData("desc\n2\n100.0\n\n")]
    [InlineData("desc\n1\n0/0\n")]
    [InlineData("desc\n1\n3/0\n")]
    [InlineData("desc\n1\n-3/2\n")]
    [InlineData("desc\n1\n0\n")]
    [InlineData("desc\n1\nfifth\n")]
    [InlineData("desc\n1\n12e.5\n")]
    [InlineData("desc\n2\n100.0\n0.0\n")]
    [InlineData("desc\n2\n100.0\n-1200.0\n")]
    public void Scala_Text_That_Is_Not_A_Scale_Is_Refused(string text)
    {
        Assert.Throws<FormatException>(() => ScalaParser.Parse(text));
    }
}
