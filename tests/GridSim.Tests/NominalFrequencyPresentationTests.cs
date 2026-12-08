using Xunit;

namespace GridSim.Tests;

/// <summary>
/// R196 (October 2026 review, S5): where the model frequency is available, a display reads it instead of a literal
/// 50 Hz. Source-level, like <see cref="DesktopPresentationSourceContractTests"/> (the test project does not reference
/// GridSim.Wpf).
/// </summary>
public class NominalFrequencyPresentationTests
{
    [Fact]
    public void Desktop_operator_frequency_colour_is_the_deviation_from_the_model_nominal()
    {
        string src = PresentationConstantsAntiDriftTests.Source("src", "GridSim.Ui", "Tabs", "Operator", "OperatorModel.cs");
        Assert.Contains("double devHz = f.FrequencyHz - f.Model.FrequencyHz;", src);
        Assert.DoesNotContain("f.FrequencyHz - 50.0", src);
    }
}
