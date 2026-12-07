# CollabWorkspace

**To put it online (free option with no credit card included), follow [DEPLOY.md](DEPLOY.md).**

Collaborative programming workspace. C# / Blazor Server (.NET 8) + Tailwind CSS.

    npm install
    dotnet run

`dotnet build` regenerates `wwwroot/app.css` through the Tailwind CLI (needs `npm install` once).
Open http://localhost:5000 (or the URL printed), enter a name, create a workspace,
then open the same workspace from a second browser window to collaborate.

State is in memory (lost on restart). Layout: Services/WorkspaceService.cs (workspaces, files,
presence, chat, edit transforms), wwwroot/js/editor.js (textarea sync), Components/Pages/*.

## Supabase (optional persistence)

    cd CollabWorkspace
    dotnet user-secrets init
    dotnet user-secrets set "ConnectionStrings:Supabase" "Host=aws-0-REGION.pooler.supabase.com;Port=5432;Database=postgres;Username=postgres.PROJECTREF;Password=YOURPASSWORD;SSL Mode=Require;Trust Server Certificate=true"
    dotnet run

Use the Session pooler string from Supabase > Connect. Tables (`workspaces`, `files`) are created
automatically on first run. Without the connection string the app runs in memory only.
For production use the environment variable ConnectionStrings__Supabase.

## Running code (Judge0)

The Run button sends the current file to a Judge0 server and shows the result to everyone in the workspace.
With no configuration it uses the free public server at https://ce.judge0.com (no key, shared and rate limited), so Run works out of the box.
To use your own server instead, set `Judge0:BaseUrl` (see below).
Languages by extension: .py .js .ts .cs .java .c .cpp .go .rs .rb .php .sh

    docker compose -f docker-compose.judge0.yml up -d

Change the secrets in the compose file first. Judge0 1.13 needs cgroup v1 (see the notes at the top of
the compose file). Keep port 2358 private. To point at another server set Judge0:BaseUrl (and
Judge0:AuthToken if it requires one), e.g. `dotnet user-secrets set "Judge0:BaseUrl" "http://host:2358"`.
Java files must declare `public class Main`.

## Editor

Monaco is installed by `npm install` and copied to wwwroot/lib/monaco by `dotnet build` (or `npm run monaco`).
