# DMS Project Documentation

## Run the project locally

Prerequisite: Docker Desktop (Linux containers) with Docker Compose. Run these
commands from the extracted repository root. No local Node.js or .NET SDK is
needed for the Docker setup.

```powershell
if (-not (Test-Path DMS/.env)) { Copy-Item DMS/.env.example DMS/.env }
```

On Linux/macOS, use `cp DMS/.env.example DMS/.env` if `.env` does not exist.
Use the example settings for local PostgreSQL, Keycloak, RabbitMQ, MinIO, and
Elasticsearch. If you have an older `.env`, add any missing settings from
the example and preserve your existing credentials.

Replace the `GEMINI_API_KEY` placeholder in `DMS/.env` with a Gemini API key
before testing document summaries. Compose maps it to the GenAI worker. Set
`GEMINI_MODEL` only if you need to override the Compose default. Keep the
real key in your local `.env`.

```powershell
docker compose -f DMS/docker-compose.yml build
docker compose -f DMS/docker-compose.yml up -d --wait
```

Compose builds MinIO from a pinned upstream release.
Allow Keycloak extra time on first startup; `--wait` does not check its login
readiness. Inspect startup with `docker compose -f DMS/docker-compose.yml logs keycloak`.

Open [DMS](http://localhost/), choose **Log in**, and sign in with
**student / student**. The dashboard lists documents. Use **Upload** to upload a
PDF, then select its filename to view details, edit its description, download it,
or manage tags and collections. The browser sends `/api` requests through nginx
to the API container.

| Service | Address |
|---------|---------|
| Frontend | http://localhost/ |
| API health | http://localhost:8081/health |
| Keycloak admin | http://localhost:8082/admin/ (admin / admin with example settings) |
| PostgreSQL | localhost:5432 (dms / dms with example settings) |
| RabbitMQ management | http://localhost:15672 (dms / dms with example settings) |
| MinIO console | http://localhost:9090 (credentials from `DMS/.env`) |
| Elasticsearch | http://127.0.0.1:9200 |

Ports 80, 5432, 5672, 8081, 8082, 9000, 9090, 9200, and 15672 must be available. The API applies database
migrations automatically. Database records, uploaded files, and Keycloak state
persist in Docker volumes. Stop the application without deleting data:

```powershell
docker compose -f DMS/docker-compose.yml stop
```

Demo credentials are for local assessment only. Keycloak provides frontend
login and logout. The API validates Keycloak access tokens. Document, tag,
and collection endpoints require authentication; missing or invalid tokens
return 401. See [how-to-start.txt](how-to-start.txt) for startup and local
development instructions.

### Verify Sprint 4 OCR search

1. Open http://localhost/ and log in with `student` / `student`.
2. Select **Upload PDF** and upload `HelloWorld.pdf`. The PDF should contain
   the word `Hello` on the page.
3. Return to **Documents**, enter `Hello` in **Search document contents**,
   and select **Search**. The results should include `HelloWorld.pdf`.
   If it does not appear immediately, wait a few seconds and search again.

If the document still does not appear, check the OCR and indexing worker logs.

```powershell
docker compose -f DMS/docker-compose.yml logs --tail=100 ocr-worker indexing-worker
```

### Document indexing

Docker Compose runs `elasticsearch-init` before starting the indexing worker.
The initializer waits for Elasticsearch to become healthy and creates the
`dms-documents` index using [documents-index.json](DMS/elasticsearch/documents-index.json).
If the index already exists, the initializer preserves its contents.

The indexing worker consumes OCR results from `ocr.results` and stores the
extracted text in Elasticsearch using the original document ID. Failed results
are retained in `ocr.results.failed`.

Set `ELASTICSEARCH_URL` and `ELASTICSEARCH_INDEX_NAME` in `DMS/.env` to override
the defaults for both the initializer and the indexing worker. The default URL
inside Compose is `http://elasticsearch:9200`. From the host, use
`http://127.0.0.1:9200`.

### Verify Sprint 5 document summaries

Follow the [Sprint 5 verification guide](docs/sprint-5-verification.md) to
check PDF upload, OCR, Gemini summarization, and retrieval in the Android app.

The GenAI worker makes up to three attempts for connection failures, timeouts, 
HTTP 429 responses, and server errors. Other API errors and invalid responses are logged without retrying. 
If processing fails, the document remains available without a generated summary.

## Run the mobile app on Windows

The Expo development build in `DMS/mobile` signs in through Keycloak and
displays documents, details, and stored AI summaries from the running DMS API.

1. Install Node.js 24 LTS, JDK 17, and
   [Android Studio](https://developer.android.com/studio).

   If you need JDK 17, run `winget install --exact --id Microsoft.OpenJDK.17`.
   Open a new PowerShell window afterward and check `java -version`. If Java
   is missing from `PATH`, set `JAVA_HOME` to your JDK 17 installation folder
   and add its `bin` directory to `PATH`.

   During Android Studio installation, include Android Virtual Device.
   On first launch, choose Standard setup, accept the licenses, and wait
   for the SDK downloads to finish.

   From the welcome screen, open More Actions > SDK Manager.
   Install the following components:

   - SDK Platforms: Android SDK Platform 37.
   - SDK Tools: Android SDK Build-Tools 37.0.0, Android SDK Platform-Tools,
     and Android Emulator.

   Click Apply and accept any additional licenses. Note the Android SDK
   Location shown in SDK Manager; use this path in step 2.

   Open More Actions > Virtual Device Manager, create a Pixel virtual
   device, download its recommended system image, and start it.
   Wait until the Android home screen appears.

   See the [Expo Windows setup guide](https://docs.expo.dev/workflow/android-studio-emulator/).

2. In PowerShell, use the SDK location shown by Android Studio if it differs
   from the default below. Wait until adb lists the emulator as device.

   ~~~powershell
   $env:ANDROID_HOME = "$env:LOCALAPPDATA\Android\Sdk"
   $env:Path = "$env:JAVA_HOME\bin;$env:ANDROID_HOME\platform-tools;$env:Path"
   java -version
   adb devices
   ~~~

   These settings apply to the current PowerShell window. Run the remaining
   commands in that window, or repeat this step in a new one.

3. Configure and start the Docker Compose stack as described above.
   On an existing Keycloak installation, open realm `dms` → **Clients** →
   **dms-frontend** → **Settings** and add `dms-mobile://oauth` under **Valid
   redirect URIs**. A fresh realm gets the redirect from the import file.

4. Forward the API and Keycloak ports from the emulator to the Windows host.
   Repeat these two commands after restarting the emulator:

   ~~~powershell
   adb reverse tcp:8081 tcp:8081
   adb reverse tcp:8082 tcp:8082
   ~~~

5. From the repository root, install dependencies from the lockfile, check
   TypeScript, and build and launch the app on the emulator.

   ~~~powershell
   Set-Location DMS/mobile
   npm.cmd ci
   npx.cmd tsc --noEmit
   npx.cmd expo run:android --device --port 8085
   ~~~

   Select the running emulator if prompted. In the app, tap **Sign in** and
   log in with `student` / `student`. If Chrome asks you to sign in on first
   launch, skip account setup to continue to Keycloak. Upload a PDF in the web
   app, then tap **Refresh** in the mobile app and open it. Tap **Refresh details**
   after processing to display its generated summary. Documents without a
   stored summary show **No summary available yet**.

For TypeScript-only changes after the first install, run
`npx.cmd expo start --dev-client --port 8085` from DMS/mobile and press A
to open the installed app. Rebuild with expo run:android after changing native
dependencies or native app settings. Port 8085 keeps Metro separate from the
DMS API on 8081.

### Windows native build path errors

If Ninja reports `Filename longer than 260 characters`, check whether Windows
long paths are enabled:

~~~powershell
Get-ItemPropertyValue 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -Name LongPathsEnabled
~~~

If it returns `1`, continue. Otherwise, follow the
[Expo Windows long-path guide](https://docs.expo.dev/troubleshooting/windows-long-paths/)
to enable it. Install **CMake 3.31.6** under **SDK Manager → SDK Tools → Show
Package Details**. Add this to `%USERPROFILE%\.gradle\gradle.properties`:

~~~properties
android.cmakeVersion=3.31.6
~~~

After a failed build with the old CMake, remove or rename the generated
`DMS/mobile/android/app/.cxx` and `DMS/mobile/android/app/build` folders before
running the build again. Look for `Overriding CMake version: 3.31.6` in the output.

## Contributors
 - **at-fhtw** - Abdulah Tepsurkaev (if24b293)
 - **gitmanPrime** - Michael Kovacevic (if23b015)
 - **domaaron** - Aaron Domingo (if24b504)

## Architecture Decisions

### ADR-001: One solution with separate projects
We use one solution for the backend, tests, and future worker applications.
This keeps development organized while allowing separate applications
to run in their own containers.

### ADR-002: Layered architecture
We separate responsibilities into four layers:

- DMS.Domain: Business entities and framework-independent business rules.
- DMS.BLL: Application services, use cases, DTOs, mapping, and repository interfaces.
- DMS.DAL: Database access and repository implementations.
- DMS.API: HTTP controllers, configuration, and dependency registration.

Project references:
- BLL → Domain
- DAL → BLL and Domain
- API → BLL and DAL
- UnitTests → BLL and Domain

Repository interfaces belong in BLL, with implementations in DAL.
This allows business logic to be tested without a production database.

### ADR-003: Technology baseline
We use C# with .NET 10 and ASP.NET Core controllers.
This meets the project requirements.
We use xUnit for unit testing and Visual Studio 2026 for development.

### ADR-004: Document collections as the additional use case
Users can organize documents into named collections.
A document can belong to multiple collections.
We represent membership through a DocumentCollection entity.
Removing a membership does not delete the document.

### ADR-005: Entity property access
Identifiers and creation timestamps have private setters.
Editable metadata has public setters, with validation performed
by BLL services. Entities must not be bound directly to API requests;
the API uses DTOs.

### ADR-006: Document collection membership
DocumentCollection connects documents and collections using their IDs.
The pair (DocumentId, CollectionId) will be the composite primary key,
preventing the same document from appearing twice in one collection.
Membership IDs have private setters and are supplied through a constructor.

### ADR-007: Onion Architecture
We structure the solution following the Onion Architecture pattern. 
Dependencies point strictly inward: outer layers depend on inner layers, 
never the reverse.

```mermaid
graph TD
    A[DMS.API<br/>Controllers, DI config] --> B[DMS.BLL<br/>Services, DTOs, Mapping]
    B --> C[DMS.Domain<br/>Entities, core business rules]
    D[DMS.DAL<br/>EF Core, Repositories] --> B
    D --> C
```

- **DMS.Domain** (center): Contains entities and core business rules with no 
  dependencies on any other layer or external framework.
- **DMS.BLL**: Contains application services, use cases, DTOs, mapping profiles, 
  and repository interfaces. Depends only on Domain.
- **DMS.DAL**: Implements the repository interfaces defined in BLL using EF Core. 
  Depends on BLL and Domain, but BLL/Domain have no knowledge of EF Core or 
  PostgreSQL specifics.
- **DMS.API** (outermost): Exposes HTTP endpoints, wires up dependency injection, 
  and translates between HTTP and the application layer.

This keeps the domain and business logic independent of infrastructure concerns 
(database, web framework), making them easier to test and allowing infrastructure 
components (e.g. the file storage backend) to be swapped without touching business 
logic. MinIO uses the existing `IFileStorage` interface.

### Runtime architecture

```mermaid
flowchart LR
    User[User browser] --> Frontend[Angular frontend / nginx]
    Frontend -->|OIDC login| Keycloak[Keycloak]
    Frontend -->|Authenticated REST API| API[ASP.NET Core API]

    API --> Postgres[(PostgreSQL)]
    API --> Files[(MinIO)]
    API -->|Publish OcrRequest| Queue[RabbitMQ queue<br/>ocr.documents]
    Queue -->|Consume and acknowledge| Worker[OCR worker]

    Worker -->|Log document ID and filename| Logs[Container logs]
```

### ADR-008: Angular frontend
The frontend is a separate Angular application in `DMS/frontend`.
It uses standalone components, Angular Router, and SCSS.

Components are grouped into feature folders, with shared pages
under `shared`. Route components are loaded lazily.

This provides a common foundation for parallel frontend development.
REST API integration, Keycloak authentication, and container deployment are implemented.

## Progress
- Created the layered solution and unit test project.
- Added project references.
- Removed generated example classes.
- Successfully built the solution.
- Added API health endpoint (GET /health returns "Healthy").
- Sprint 1: implemented domain model, EF Core + Npgsql persistence, repositories,
  business services, REST API with Swagger UI, local file storage and unit tests.
- Sprint 2: Angular dashboard, PDF upload, document details, downloads,
  description editing, deletion, tags, collections, and Keycloak frontend login.
  Docker Compose runs nginx, the API, PostgreSQL, and Keycloak together.
- Sprint 3: API bearer-token validation, centralized exception handling,
  RabbitMQ-backed OCR request publishing, and a containerized OCR worker.
  Uploads publish a document ID and filename to `ocr.documents`; the worker
  logs and acknowledges each successfully processed message.
- Sprint 4 (S4-01): new uploads go to the private `documents` bucket, which is
  created on the first upload. PostgreSQL keeps the metadata and object key.
  The OCR message includes that same key so a worker can read the object
  from `http://minio:9000` with MinIO credentials. Existing uploads remain
  available through the API from the `dms_data` volume.
- Sprint 5: Gemini generates summaries from OCR results. The API stores
  summaries in PostgreSQL and exposes them to the Expo Android app.
- Frontend installation, development, build, and testing instructions
  are available in [DMS/frontend/README.md](DMS/frontend/README.md).

## Versioning

At sprint submission time, create an annotated `sprint-N` tag on the approved
commit from `main` and push the tag. The Sprint release workflow runs frontend
and backend builds and tests, Android TypeScript and bundle checks, and Docker
Compose startup checks. When those checks pass, it publishes `dms-sprint-N.zip`
with the GitHub release for the tag.

| Tag | Sprint | Description |
|-----|--------|-------------|
| sprint-1 | Sprint 1 | REST API, EF Core persistence, repository pattern, AutoMapper |
| sprint-2 | Sprint 2 | Angular frontend, Docker Compose deployment, and Keycloak login |
| sprint-3 | Sprint 3 | API security, error handling, RabbitMQ OCR queue, and OCR worker |
| sprint-4 | Sprint 4 | MinIO document storage, PDF OCR, Elasticsearch indexing, and document content search |
| sprint-5 | Sprint 5 | Gemini document summaries, persistent summary retrieval, and the Android app |

For Sprint 5, download `dms-sprint-5.zip` from the `sprint-5` release and
upload that archive to Moodle. It contains the tracked project source and
`DMS/.env.example`; create `DMS/.env` locally after extracting it.

### Technology versions (introduced in Sprint 1)
- .NET 10 SDK 10.0.401, target framework net10.0.
- EF Core 10.0.12 (Microsoft.EntityFrameworkCore + Microsoft.EntityFrameworkCore.Relational).
- Npgsql.EntityFrameworkCore.PostgreSQL 10.0.3.
- Microsoft.EntityFrameworkCore.Design 10.0.12 (API project, for `dotnet ef`).
- Swashbuckle.AspNetCore 10.2.3 (Swagger UI at /swagger).
- Moq 4.20.72 (unit test mocking).
- xUnit 2.9.3 / xunit.runner.visualstudio 3.1.4 / Microsoft.NET.Test.Sdk 17.14.1.

## Testing Strategy
- Use xUnit to test business rules and application services.
- Use repository mocks or test doubles so unit tests do not require PostgreSQL.
- Verify database persistence separately against PostgreSQL.
- Verify the complete document workflow through an automated
  [end-to-end integration test](#end-to-end-integration-test).
- Achieve greater than 70% code coverage for code reviews.
- Record test commands, results, and coverage scope as tests are implemented.
- Use Vitest for Angular component tests.
- Frontend CI runs dependency installation, production build,
  and tests through GitHub Actions.

## End-to-end integration test

The `DMS.IntegrationTests` project verifies the complete document workflow
against the running Docker Compose environment using xUnit and the REST API.

The test performs the following steps:

1. Authenticate with Keycloak using the OAuth 2.0 Client Credentials flow.
2. Upload a sample PDF through the REST API.
3. Wait for asynchronous OCR processing and Elasticsearch indexing.
4. Search for the known term `sunflower` and verify the uploaded document ID.
5. Retrieve and verify the persisted document metadata.
6. Download the original PDF and compare its contents byte by byte.
7. Clean up the uploaded document and its Elasticsearch entry.

### Prerequisites

- Docker Desktop with Linux containers and Docker Compose.
- .NET 10 SDK.
- PowerShell for the commands below.
- Available service ports as listed under [Run the project locally](#run-the-project-locally).

Run all commands from the repository root using the default local service
addresses and Elasticsearch index name (`dms-documents`).

### 1. Start the integration test environment

Create the local environment file if it does not already exist.

```powershell
if (-not (Test-Path DMS/.env)) { Copy-Item DMS/.env.example DMS/.env }
```

Start the required services with the integration test override.

```powershell
docker compose -f DMS/docker-compose.yml -f DMS/docker-compose.integration.yml up -d --build --wait --wait-timeout 180 keycloak dms-api ocr-worker indexing-worker
```

Docker Compose starts the required dependencies automatically, including
PostgreSQL, RabbitMQ, MinIO and Elasticsearch.

The [integration test override](DMS/docker-compose.integration.yml)
disables forwarding OCR results to the GenAI queue while preserving
Elasticsearch indexing. The frontend and GenAI worker are not required.
The Gemini API key placeholder in `.env.example` can remain unchanged.

Allow additional time for Keycloak to finish initializing on first startup.

### 2. Configure the Keycloak test client

Perform this setup once per Keycloak realm.

1. Open the [Keycloak Admin Console](http://localhost:8082/admin/).
2. Sign in with `admin` / `admin` when using the example configuration.
3. Select the `dms` realm.
4. Navigate to **Clients → Import client**.
5. Import [dms-integration-tests.json](DMS/src/DMS.IntegrationTests/Keycloak/dms-integration-tests.json).
6. Save the client configuration.
7. Open the `dms-integration-tests` client and select **Credentials**.
8. Copy the generated client secret.

If the client already exists, verify that its configuration matches
the settings below before reusing its existing secret.

#### Required client configuration

| Setting | Value |
|---|---|
| Realm | `dms` |
| Client ID | `dms-integration-tests` |
| Client type | OpenID Connect |
| Client authentication | On (confidential client) |
| Client authenticator | Client ID and Secret |
| Service account roles | On |
| Standard flow | Off |
| Implicit flow | Off |
| Direct access grants | Off |
| Full scope allowed | Off |
| Required realm roles | None |
| Required client roles | None |
| Additional requested scopes | None |

#### Required audience mapper

The REST API validates the access token audience against `dms-api`.
A client created manually without the audience mapper can successfully
obtain an access token but receive `401 Unauthorized` from the API.

The provided client JSON already includes this mapper.

For manually created clients, navigate to:

**Clients → dms-integration-tests → Client scopes →
dms-integration-tests-dedicated → Mappers**

Add an Audience mapper with the following settings.

| Setting | Value |
|---|---|
| Mapper type | Audience |
| Name | `dms-api-audience` |
| Included Client Audience | Leave empty |
| Included Custom Audience | `dms-api` |
| Add to access token | On |
| Add to ID token | Off |

Save the mapper and rerun the integration test to obtain a new token.

#### Client provisioning

The integration test is intended to be reproducible on any developer's
local Docker environment.

The test client is provided as a separate, importable Keycloak client
configuration. It is not automatically provisioned by the default
realm import or Docker Compose.

A one-time client import is required per Keycloak realm.
Each environment uses its own locally generated client secret.

Automatic provisioning is outside the scope of this PR.

### 3. Set the client secret

Run the following commands in PowerShell and enter the client secret
when prompted.

```powershell
$secret = Read-Host "Keycloak client secret" -AsSecureString
$env:DMS_TEST_CLIENT_SECRET = [System.Net.NetworkCredential]::new("", $secret).Password
```

The environment variable is available to processes started from the current
PowerShell session. Repeat this step when opening a new terminal.

Never commit the client secret or generated access tokens.

### 4. Execute the integration test

Run the following command in the same PowerShell session.

```powershell
dotnet test DMS/src/DMS.IntegrationTests/DMS.IntegrationTests.csproj --filter "Category=Integration" --logger "console;verbosity=normal"
```

The test uses the included [sample PDF](DMS/src/DMS.IntegrationTests/TestData/sample.pdf),
which contains the sentence `The sunflower is yellow.`

The search term is absent from the uploaded filename and description,
ensuring that the search verifies OCR-extracted text.

### 5. Expected results

The following test should pass:

```text
UploadDocument_ShouldBecomeSearchableAndRetrievable
```

Expected test summary:

```text
Total tests: 1
Passed: 1
Failed: 0
Skipped: 0
```

The test polls the search endpoint every two seconds for up to 90 seconds.
If the document does not become searchable within that period, the test
fails with a timeout message containing the document ID and search term.

Each execution uses a unique filename. After a successful upload, a
`finally` block attempts to remove the document from PostgreSQL, MinIO
and Elasticsearch, including when a subsequent assertion fails.

The test can be executed repeatedly without manual cleanup under normal
operating conditions.

### Troubleshooting

| Problem | Suggested action |
|---|---|
| Missing client secret | Set `DMS_TEST_CLIENT_SECRET` in the current terminal. |
| Authentication fails | Verify the Keycloak client secret, service account and API audience. |
| Search endpoint returns HTTP 404 | Rebuild the API using the startup command above. |
| Search timeout | Check the OCR worker, indexing worker and Elasticsearch logs. |
| Connection refused | Verify that the required Docker containers are running. |

Inspect the relevant service logs with:

```powershell
docker compose -f DMS/docker-compose.yml -f DMS/docker-compose.integration.yml logs --tail=100 dms-api ocr-worker indexing-worker elasticsearch
```

### Restore normal application behaviour

After testing, recreate the OCR worker without the integration test
override to restore forwarding of OCR results to the GenAI queue.

```powershell
docker compose -f DMS/docker-compose.yml up -d --force-recreate --no-deps ocr-worker
```

Follow the normal application startup instructions to start the remaining
services if required.

### Continuous integration

The integration test is marked with the xUnit trait `Category=Integration`.
The backend CI job builds the complete solution and excludes integration
tests from the unit test execution because they require external services
and a configured Keycloak client.

Run the unit tests independently with:

```powershell
dotnet test DMS/DMS.sln --configuration Release --filter "Category!=Integration"
```

## Local authentication server

We use Keycloak 26.8.0 as the authentication server.
It runs in development mode with a built-in database for local use.

With Docker Desktop running, execute this from the repository root:

```powershell
docker compose -f DMS/docker-compose.yml up -d keycloak
```

Wait for startup, then use these local demo accounts:

| Account | Username | Password |
|---------|----------|----------|
| Administrator | admin | admin |
| Test user | student | student |

- [Admin console](http://localhost:8082/admin/)
- [Test user account page](http://localhost:8082/realms/dms/account/)
- Application realm: `dms`
- Frontend client: `dms-frontend`, a public OpenID Connect client

The file `DMS/keycloak/dms-realm.json` creates the realm, frontend
client, and test user automatically on a fresh installation.
The test user receives `default-roles-dms` for account-page access.

Settings persist in the `keycloak_data` Docker volume.
Startup import skips existing realms, so editing the JSON does
not update a realm that already exists.

For an existing realm, add an Audience mapper to the dms-frontend
dedicated client scope: name dms-api-audience, Included Custom Audience
dms-api, Add to access token enabled, and Add to ID token disabled.
Log out and log back in afterward.

## Postman authentication

Import `postman/DMS.postman_collection.json` into Postman.
The collection uses OAuth 2.0 Authorization Code with PKCE.

For an existing Keycloak realm, open the admin console, select
realm `dms`, then Clients → dms-frontend → Settings.
Add this Valid redirect URI and save:

https://oauth.pstmn.io/v1/browser-callback

Fresh realms receive this callback from the realm import file.
Startup import does not update existing realms.

With the application running:

1. Open the DMS API collection's Authorization tab.
2. Confirm Authorization Code (With PKCE), SHA-256, and client
   `dms-frontend`. Leave Client Secret empty.
3. Enable Authorize using browser and confirm the callback above.
4. Select Get New Access Token and log in with student / student.
5. Select Use Token.
6. Send GET http://localhost:8081/api/documents with authorization
   inherited from the collection. Expect HTTP 200.
7. Temporarily select No Auth on that request. Expect HTTP 401,
   then restore Inherit auth from parent.

Do not commit generated access or refresh tokens.

Verification status: collection import and interactive authentication
are pending manual testing.

## Team workflow

We track our work on the [Kanban board](https://github.com/users/gitmanPrime/projects/2).

- Assign each issue to the responsible team member.
- Move it to Ready when it can be started, then In progress when work begins.
- Create a branch from the latest main for each issue.
- Make small commits with clear messages.
- Open a pull request into main and include `Closes #<issue-number>` in its description.
- Move the issue to Review / Verification and ask another team member to review it.
- After review, successful checks, and merging, move the issue to Done.

## Lessons Learned

- **Test Architecture Refactoring:** Moving from a single monolithic test project to layer-specific test projects (`DMS.BLL.UnitTests`, `DMS.API.UnitTests`) significantly improved project modularity and aligned the testing structure with our Onion Architecture layers.
- **Benefits of Onion Architecture:** Strictly adhering to the Dependency Inversion Principle ensures that business logic remains completely independent of frameworks and infrastructure. This not only facilitates unit testing via mocks but also makes future changes (such as replacing local file storage with MinIO) risk-free.
- **Namespace and Dependency Management during Refactorings:** Splitting test projects highlighted the importance of precise project references to avoid naming conflicts (such as duplicate options classes) and compiler errors.
