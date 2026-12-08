GridSim.Core SDK
================

This folder holds the GridSim.Core library for your own .NET code:

  GridSim.Core.dll        the library (net10.0)
  GridSim.Core.xml        its XML documentation, picked up by Visual Studio and VS Code next to the dll
  GridSim.Core.deps.json  its dependency list (none outside the .NET runtime)

Use it from a project with a plain file reference:

  <ItemGroup>
    <Reference Include="GridSim.Core">
      <HintPath>%LOCALAPPDATA%\Programs\GridSim\sdk\GridSim.Core.dll</HintPath>
    </Reference>
  </ItemGroup>

(or use $(GRIDSIM_HOME)\sdk\GridSim.Core.dll when the installer set GRIDSIM_HOME). The project needs the .NET 10 SDK;
the installed GridSim apps themselves carry their own runtime and need no .NET install.

Licence: LICENSE.md in this folder (free up to 1,500 buses, with attribution; read it). Third-party notices:
THIRD-PARTY-NOTICES.md. There is no NuGet package yet.
