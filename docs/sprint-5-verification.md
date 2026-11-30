# Sprint 5 submission verification

Verified on 30 November 2026 using Docker Desktop with Linux containers and
the Pixel 10 Android emulator. Use the local setup and Gemini key instructions
in the [project README](../README.md#run-the-project-locally).

## Docker Compose and Android

Run these commands from the repository root:

```powershell
docker compose -f DMS/docker-compose.yml build
docker compose -f DMS/docker-compose.yml up -d --no-build --wait
docker compose -f DMS/docker-compose.yml ps --all
```

All three commands completed successfully. The application services were
running, and `elasticsearch-init` exited with code `0`. The frontend at
`http://localhost/`, API at `http://localhost:8081/health`, and Keycloak realm
discovery at `http://localhost:8082/realms/dms/.well-known/openid-configuration`
responded successfully.

The Android TypeScript check and JavaScript bundle passed. On the Pixel 10
emulator, we verified Keycloak sign-in, the live document list, and a stored
summary in the document detail screen. See the [Android setup](../README.md#run-the-mobile-app-on-windows).

## Reproduce the summary check

1. Sign in to the web app as `student` and upload a one-page PDF with visible
   text. The authenticated REST upload is `POST /api/documents` with a
   multipart `file` field. The API listens on port `8080` inside its container;
   the host publishes it at `http://localhost:8081/api/documents`.
2. Record the document ID from the HTTP `201` response. The OCR worker extracts
   text, the GenAI worker calls Gemini, and the API persists the result in
   PostgreSQL. No manual action is needed between these steps.
3. Use the same ID in `GET /api/documents/{id}` with a valid Keycloak bearer
   token. Expect HTTP `200` and a non-empty `summary` after processing. See the
   [Postman authentication steps](../README.md#postman-authentication) for a token.
4. Open the uploaded document in the Android app. Tap **Refresh details** if
   the worker is still processing the PDF. The app should show the same summary.

To trace processing by document ID, check:

```powershell
docker compose -f DMS/docker-compose.yml logs --tail=100 ocr-worker genai-worker dms-api
```

## Observed results

| Case | Result |
|------|--------|
| `Blank summary smoke test.pdf`, ID `0db1dda3-95f0-4f5e-bd61-e43718f6b008` | Upload returned HTTP `201`. OCR extracted zero characters, and the GenAI worker logged that it skipped summarization. PostgreSQL and the document detail response both had a null summary. |
| `Mobile smoke test.pdf`, ID `28f89c5e-18a7-4335-9146-f3441b38986b` | The subsequent upload returned HTTP `201`. OCR extracted 71 characters. The GenAI worker published a Gemini summary to `genai.summaries`, and the API logged saving the same document ID. A PostgreSQL query and authenticated detail request confirmed a non-empty stored summary. |
| Document list without a bearer token | HTTP `401`. An authenticated request returned the live list. |

The earlier successful test document `3de3dcd3-b5ef-4592-ad27-2b5882e18205`
also retained its summary after the API and worker containers were recreated.
