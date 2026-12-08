using System.Reflection;
using Xunit;

namespace GridSim.App.Tests;

/// <summary>
/// experiment/accel-tier: the AppProjectReferenceTests rule extended to GridSim.Drivers (user-space access to the stock GPU
/// drivers). The Avalonia app reaches no driver library, directly or through another GridSim assembly.
/// </summary>
public sealed class AppDriversReferenceTests
{
    [Theory]
    [InlineData("GridSim.App")]
    [InlineData("GridSim.App.Desktop")]
    public void The_app_assemblies_do_not_reference_GridSim_Drivers(string assemblyName)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<Assembly>();
        queue.Enqueue(Assembly.Load(new AssemblyName(assemblyName)));
        while (queue.Count > 0)
        {
            Assembly a = queue.Dequeue();
            if (!seen.Add(a.GetName().Name!)) continue;
            foreach (AssemblyName r in a.GetReferencedAssemblies())
            {
                Assert.False(string.Equals(r.Name, "GridSim.Drivers", StringComparison.OrdinalIgnoreCase),
                    $"{a.GetName().Name} references GridSim.Drivers; the Avalonia app must not depend on it");
                if (r.Name!.StartsWith("GridSim.", StringComparison.Ordinal)) queue.Enqueue(Assembly.Load(r));
            }
        }
        Assert.Contains("GridSim.Core", seen);
    }
}
