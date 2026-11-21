# Workflows

## Dev build path (standing rule)

Every dev build of the friends plugin is built into this main working tree, never into a new folder or a worktree (the old wt-1527-plugin worktree was removed on 21 Nov):

    C:\Users\zimme\RiderProjects\XivMate.DataGathering.Forays.Dalamud\XivForays.Plugin\bin\x64\Release\XivForays.Plugin.dll

This is the path Dalamud loads as a dev plugin, so the path never has to be changed. Build with:

    dotnet build XivForays.Plugin/XivForays.Plugin.csproj -c Release -p:Platform=x64

(Without `-p:Platform=x64` the output lands in `bin\Release`, which Dalamud does not load.)
If the dll is locked because the game has it loaded, wait for the plugin to be unloaded and retry.
The installed release build must stay disabled while the dev build is used, or uploads are duplicated.
