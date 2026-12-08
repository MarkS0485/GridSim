using Avalonia.Media;

namespace GridSim.SchemaEditor.Gui.Map;

/// <summary>
/// The map's "lines": voltage CLASSES, not exact voltages (owner, 2026-11-29: "voltages change all around the world, the
/// classes don't"). Every nominal kV in a case falls into one class, so a 400/275/132 kV case and a 380/220/110 kV case
/// get the same layers, the same layout order (highest class first, <see cref="TubeLayout"/>) and the same colours.
/// THE CLASS TABLE IS HERE AND ONLY HERE: lower bound of each class (kV), highest class first; colours are the GridSim
/// palette (Theme/Palette.axaml) plus the brand mark's teal (#55C1B5, the logo's lines) for the EHV spine. The legend
/// shows each class with the kV values actually found in the case.
/// </summary>
internal static class TubeBands
{
    /// <summary>The brand mark's tile colour: the map's background and the stations' outline.</summary>
    public static readonly Color Tile = Color.Parse("#102A35");

    /// <summary>The brand mark's station white.</summary>
    public static readonly Color Station = Color.Parse("#F5F3ED");

    /// <summary>The voltage classes: lowest kV of the class, colour, name. Highest class first.</summary>
    public static readonly (double MinKv, Color Colour, string Name)[] All =
    {
        (450, Color.Parse("#E6EDF3"), "UHV class (500 kV and above)"),       // 500, 735, 765 ...   palette Text
        (300, Color.Parse("#55C1B5"), "EHV class (330-420 kV)"),             // 330, 345, 380, 400   logo teal: the spine
        (180, Color.Parse("#FF5B5B"), "220-275 kV class"),                   // 220, 230, 275        palette Red
        (90, Color.Parse("#F3C13A"), "110-150 kV class"),                    // 110, 115, 132, 138, 150   palette Amber
        (45, Color.Parse("#2FD27F"), "60-70 kV class"),                      // 60, 66, 69           palette Green
        (16, Color.Parse("#21C7E6"), "20-35 kV class"),                      // 20, 22, 25, 33, 35   palette Accent
        (8, Color.Parse("#8492A0"), "10-15 kV class"),                       // 10, 11, 13.8, 15     palette Muted
        (3, Color.Parse("#5E6B78"), "3-7 kV class"),                         // 3.3, 6, 6.6          Muted, darker
        (double.NegativeInfinity, Color.Parse("#45505C"), "LV class (below 3 kV)"),
    };

    /// <summary>The class index of a nominal voltage (0 = the highest class).</summary>
    public static int Of(double kv)
    {
        for (int i = 0; i < All.Length; i++) if (kv >= All[i].MinKv) return i;
        return All.Length - 1;
    }
}
