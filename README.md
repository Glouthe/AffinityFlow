# Stashie

Community plugin for GameHelper 3.0.9. GameHelper adaptation inspired by [exCore2/Stashie](https://github.com/exCore2/Stashie).

Install in GameHelper with Plugins > Add from GitHub using this repository URL. Downloadable releases contain the plugin DLL and plugin.json.

Build with the .NET 10 SDK and an extracted GameHelper installation. For example:

```powershell
dotnet build Source/Stashie.csproj -c Release -p:GameHelperRoot="C:/Games/GameHelper" -p:Version=1.0.1
```

The Publish release workflow builds against the selected GameHelper version and prepares a versioned GitHub release. Local game settings and market caches are excluded.
