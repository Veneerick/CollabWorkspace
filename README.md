# CollabWorkspace

Collaborative programming workspace. C# / Blazor Server (.NET 8) + Tailwind CSS.

    npm install
    dotnet run

`dotnet build` regenerates `wwwroot/app.css` through the Tailwind CLI (needs `npm install` once).
Open http://localhost:5000 (or the URL printed), enter a name, create a workspace,
then open the same workspace from a second browser window to collaborate.

State is in memory (lost on restart). Layout: Services/WorkspaceService.cs (workspaces, files,
presence, chat, edit transforms), wwwroot/js/editor.js (textarea sync), Components/Pages/*.
