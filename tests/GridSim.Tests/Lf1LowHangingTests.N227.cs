using GridSim.Web.Api;
using Xunit;

namespace GridSim.Tests;

public partial class Lf1LowHangingTests
{
    // =================================================================================================================
    // N227: /ws/sim names an unknown property (the socket test is in WebHostDoc2Tests). (Its SSO origin tests went
    // with the estate single sign-on, retired and removed 2026-12-06.)
    // =================================================================================================================

    [Fact]
    public void N227_the_control_frame_field_list_is_the_record_s_own()
    {
        Assert.Equal(new[] { "action", "case", "source", "fps", "value", "solver", "assetGraph", "waveField" },
            SimWebSocket.ControlFieldsInOrder);
    }
}
