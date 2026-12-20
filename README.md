# Check Performance Data

## Getting started / Setup

Prerequisites

- [Git](https://git-scm.com/downloads) (for getting a copy of the source code and contributing changes)
- [.NET 10 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) (for building and running the C#/.NET web
  application). `global.json` names the version that CI uses. Install that version, or a later patch of the same
  feature band (the first digit of the last number). For 10.0.403, that is 10.0.403 or a later 10.0.4xx. If
  `dotnet` says that it cannot find a compatible SDK, install the version in `global.json`.
- ~~[Node.js](https://nodejs.org/en/download/) (for building web artefacts: (S)CSS, JS, etc.)~~
- IDE/Editor of choice (e.g., Visual Studio, Visual Studio Code, JetBrains Rider, etc.)
- [Docker Desktop](https://docs.docker.com/desktop/) (for development time hosting of dependencies)

Email works with no setup: GOV.UK Notify sends are logged rather than sent by default. See
[`docs/technical/local-development/notify-configuration.md`](docs/technical/local-development/notify-configuration.md) to send through a real Notify
service.

## Infrastructure validation workflow

The scheduled workflow defined in `.github/workflows/validate-infra.yml` runs Terraform plan validations for the AKS cluster plus domains infrastructure/environment each day at **07:00 UTC** against **production** only. Failures and drift notifications are sent to the SD Infra alerts Teams channel via the `TEAMS_WEBHOOK_URL_INFRA` secret.


Clone the repository
```sh
git clone https://github.com/DFE-Digital/check-performance-data
```

Build the C#/.NET solution
```sh
dotnet build
```

After adding, removing or changing a package, `dotnet restore` rewrites the affected `packages.lock.json` files; commit them with the change. CI restores in locked mode and fails on a stale or missing lock file.

Confirm tests are passing locally
```sh
dotnet test
```

```sh
docker compose up --build -d
```

docker compose  -- profile web up
docker compose  -- rules_engine web up

## Licence

Unless stated otherwise, the code in this repository uses the [MIT License](LICENCE).

The documentation is &copy; Crown copyright. It is available under the terms of the
[Open Government Licence v3.0](https://www.nationalarchives.gov.uk/doc/open-government-licence/version/3/).

These licences do not cover third-party code and assets. Each of these keeps its own licence:

- The libraries in `src/DfE.CheckPerformanceData.Web/wwwroot/lib/`. Each folder has the licence file of its library.
  TinyMCE uses the GNU General Public License, version 2 or later.
- The minified GOV.UK, DfE and Ministry of Justice files in `src/DfE.CheckPerformanceData.Web/wwwroot/css/`,
  `src/DfE.CheckPerformanceData.Web/wwwroot/js/` and `maintenance_page/html/stylesheets/`.
- The GOV.UK and Ministry of Justice images, icons and web manifest in
  `src/DfE.CheckPerformanceData.Web/wwwroot/assets/images/`, `maintenance_page/html/assets/images/` and
  `maintenance_page/html/assets/rebrand/`.
- The Material Symbols icons. See
  `src/DfE.CheckPerformanceData.Web/wwwroot/images/icons/LICENSE-material-symbols.txt`.
- The GDS Transport font files in `maintenance_page/html/assets/fonts/`. The font is for use on GOV.UK only.
