using System.Text;
using TubeCadCam.Infrastructure;

namespace TubeCadCam.Tests;

public class StepImportTests
{
    [Theory]
    [InlineData("#1,#5,#6,#2", true)]
    [InlineData("#1,#6,#5,#2", false)]
    [InlineData("#6,#5,#1,#2", true)]
    public async Task Faceted_prism_requires_a_simple_side_boundary(string sideLoop, bool valid)
    {
        const string data = "ISO-10303-21;HEADER;ENDSEC;DATA;" +
            "#1=CARTESIAN_POINT('',(0.,0.,0.));#2=CARTESIAN_POINT('',(100.,0.,0.));" +
            "#3=CARTESIAN_POINT('',(100.,20.,0.));#4=CARTESIAN_POINT('',(0.,20.,0.));" +
            "#5=CARTESIAN_POINT('',(0.,0.,10.));#6=CARTESIAN_POINT('',(100.,0.,10.));" +
            "#7=CARTESIAN_POINT('',(100.,20.,10.));#8=CARTESIAN_POINT('',(0.,20.,10.));" +
            "#10=POLY_LOOP('',(#1,#4,#8,#5));#11=POLY_LOOP('',(#2,#6,#7,#3));" +
            "#12=POLY_LOOP('',(#1,#5,#6,#2));#13=POLY_LOOP('',(#4,#3,#7,#8));" +
            "#14=POLY_LOOP('',(#1,#2,#3,#4));#15=POLY_LOOP('',(#5,#8,#7,#6));" +
            "#20=FACE_OUTER_BOUND('',#10,.T.);#21=FACE_OUTER_BOUND('',#11,.T.);" +
            "#22=FACE_OUTER_BOUND('',#12,.T.);#23=FACE_OUTER_BOUND('',#13,.T.);" +
            "#24=FACE_OUTER_BOUND('',#14,.T.);#25=FACE_OUTER_BOUND('',#15,.T.);" +
            "#30=FACE('',(#20));#31=FACE('',(#21));#32=FACE('',(#22));" +
            "#33=FACE('',(#23));#34=FACE('',(#24));#35=FACE('',(#25));" +
            "#40=CLOSED_SHELL('',(#30,#31,#32,#33,#34,#35));#41=FACETED_BREP('',#40);" +
            "#50=(LENGTH_UNIT()NAMED_UNIT(*)SI_UNIT(.MILLI.,.METRE.));ENDSEC;END-ISO-10303-21;";
        string input = data.Replace("#1,#5,#6,#2", sideLoop, StringComparison.Ordinal);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
        var result = await new FacetedStepImporter().ImportAsync(stream);
        if (!valid)
        {
            Assert.False(result.IsSuccess);
            Assert.Contains(result.Issues, issue => issue.Code == "step.unsupported-geometry");
            return;
        }
        Assert.True(result.IsSuccess, string.Join(";", result.Issues.Select(i => i.Message)));
        Assert.Equal(100, result.Value.Part.LengthMm, 6);
        Assert.Equal(200, result.Value.Part.Profile.CrossSectionAreaMm2, 6);
    }

    [Fact]
    public async Task Invalid_input_is_rejected()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("invalid"));
        Assert.False((await new FacetedStepImporter().ImportAsync(stream)).IsSuccess);
    }
}
