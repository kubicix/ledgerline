# M6 implementation decisions

These decisions keep their rationale and what each costs if wrong. This file covers
Milestone 6 (M6-T01 to M6-T06, the Blazor demo UI). M6-T07, the optional Angular admin
panel, was skipped by the owner's decision of 2026-11-28 and was not built.
Entries that a later fix reversed say so; the current state is stated in the entry.
The M5 equivalent is [M5 decisions](m5-decisions.md).

## Rulings

Setup and process:
- Setup: Ruling: Implementers never commit. The orchestrator re-runs the Prove command and the build, ticks Done, and commits with the plan's message before the task review. Review fixes land as `fix:` follow-up commits. Cost if wrong: history only.
- Setup: Ruling: The hosted `system-tests` job on `main` was red after the M5 part B merge (three tests, PostgreSQL error 57P01), and a rerun was red again. The owner delegated the call. M6 started in parallel because it touches no backend, harness or CI code. A separate session found the cause (pooled Npgsql connections that survived the switch between the two system-test stack shapes) and fixed it in `ComposeStack.DownAsync`; it was merged through [PR #33](https://github.com/kubicix/ledgerline/pull/33) and `main` was green again before M6 finished. Cost if wrong: M6 would have landed on a red `main`.
- Setup: Ruling: `RunTests.Job_is_scheduled_at_0030_utc` asserted the next fire time after a fixed instant on 2026-11-28, and a stored trigger never fires before its start time, so the test failed on every day from 2026-11-29 on. It now probes a far-future instant. Test only; merged to `main` with PR #33. Cost if wrong: one test-only commit outside the M6 file list.
- Setup: Ruling: `origin/main` (PR #33) was merged into `milestone-6` with a merge commit, no rebase. Cost if wrong: one merge commit in the branch history.
- Setup: Ruling: The owner asked on 2026-11-30 for screenshots during the run and for a README that explains as much as possible while staying short, with diagrams and screenshots. The README work in M6-T06 therefore went beyond the plan's two screenshots: four screenshots, a login and token flow diagram, a pages-by-role table, a table of contents and status updates. No existing measured claim, number or test name was changed. Cost if wrong: README edits beyond the plan's Demo UI section, revertible.

Task 1 (Blazor project with OIDC login):
- Task 1: Ruling: `bunit` 2.15.2 (MIT, `net10.0` target, test-framework agnostic) and `Microsoft.AspNetCore.Authentication.OpenIdConnect` 10.0.15 were verified on nuget.org and recorded in ADR 0000. Cost if wrong: a restore failure.
- Task 1: Ruling: The web project references `Ledgerline.BuildingBlocks.Web` only for telemetry and the health endpoints. It does not call `AddLedgerlineWebDefaults`, because JWT bearer, the Redis idempotency store and the API problem pipeline do not fit a cookie UI. A new architecture test, `Web_does_not_reference_contracts_or_messaging`, pins the boundary. Cost if wrong: a default the chart expects is missing.
- Task 1: Ruling: Configuration keys are `Auth:Authority` (the issuer, browser-facing `http://localhost:8081/realms/ledgerline`), `Auth:MetadataAddress` (optional backchannel discovery URL, `keycloak:8081` in containers), `Auth:ClientId`, `Auth:RequireHttpsMetadata` and `Gateway:BaseUrl`. Measured against Keycloak 26.8.2: discovery fetched from a container keeps the issuer and the browser endpoints on `localhost:8081` and puts the token, key, userinfo and pushed-authorization endpoints on `keycloak:8081`, so the issuer split needs configuration only. Cost if wrong: container configuration rework.
- Task 1: Ruling: Tokens are reachable from a circuit through a singleton `ITokenStore` keyed by the Keycloak `sid` and a singleton `IUserTokenProvider` that refreshes with a 30 second margin. One web replica follows from the in-memory store. Cost if wrong: sessions are lost on restart (they are re-seeded from the cookie).
- Task 1: Ruling: The store's write paths are separate so that no refresh token is posted twice and no ended session is revived: `Set` is the sign-in write (always stores, clears the ended mark), `TrySeed` is the cookie re-seed (add if absent, refused for an ended session), `TryReplace` is the refresh write (compare-and-set), `TryEnd` is the failed-refresh write (compare-and-remove), and `Remove` is logout. The refresh call runs on its own 30 second limit, not on a caller's cancellation. An earlier premise, that a new login has a new `sid`, was wrong (`sid` names the Keycloak SSO session) and was corrected in fix round 2. Cost if wrong: ended marks and abandoned sessions stay in memory for the life of the process; a server restart forgets ended marks.
- Task 1: Ruling: `System.Diagnostics.DiagnosticSource` 11.0.0 resolves transitively through the existing OpenTelemetry packages. It did so before M6 (Gateway and its tests), and no Microsoft.AspNetCore or Microsoft.Extensions package is on 11.x. Cost if wrong: a constraint breach that predates M6.
- Task 1: Ruling: Realm roles are read from the access token payload at sign-in (the realm's `roles` mapper is not on the ID token). The token comes from the token endpoint over the backchannel in the same response as the validated ID token. The roles only drive menus; the gateway and the services enforce them. Cost if wrong: a role change at Keycloak shows in the UI only after the next login.

Task 2 (API client and wallets page):
- Task 2: Ruling: `AccessTokenHandler` depends only on the singleton provider and reads the session id from `HttpRequestMessage.Options`, because handlers created by `IHttpClientFactory` live outside the circuit's DI scope. `LedgerlineApi` takes the `sid` from the circuit's `AuthenticationStateProvider`. No token means no request. Cost if wrong: handler rework.
- Task 2: Ruling: A 401 from the gateway is a non-retryable problem with a "Log in again" link, not an automatic redirect, so a gateway that rejects every token cannot loop the browser between the page and Keycloak. Cost if wrong: one extra click.
- Task 2: Ruling: `IdempotentAction` holds one key per user action. The key is kept on a transport failure, a timeout, 408, 409 `request-in-progress`, 429, 5xx and a success answer whose body cannot be read; it is dropped after success and after any other 4xx, 422 included. Cost if wrong: a duplicate request, or a key reused where a fresh one was meant.

Task 3 (top-up and transfer pages):
- Task 3: Ruling: Only `.` is accepted as the decimal separator; `,` is invalid, as are signs, exponents and more than two fraction digits. Cost if wrong: a user who types `1,50` sees "invalid amount".
- Task 3: Ruling: The transfer destination is a plain wallet id field, because the backend has no lookup; the Wallets table shows ids. Cost if wrong: demo ergonomics only.
- Task 3: Ruling: While polling, a transport error or a 5xx is retried within the same 30 second budget and any 4xx is shown. A timeout is shown as "still in progress" with a Refresh button, not as a failure. Cost if wrong: a slow payment looks unfinished for longer.

Task 4 (merchant payment pages):
- Task 4: Ruling: The pay page takes the merchant wallet id as text, pre-filled from an optional `?merchant=` query. The merchant page shows a payment link per merchant wallet. `PaymentPoller` takes optional extra stop statuses (`Authorized` for a manual capture) and has `WaitForRefundAsync`. Cost if wrong: demo ergonomics; no business rule is involved.
- Task 4: Ruling: Capture has two buttons, "Capture full" and "Capture partial", so that an empty or unreadable amount can never become a full capture. A full capture and a void send no body, which the endpoints accept. Cost if wrong: one extra button.

Task 5 (statement, notifications, admin pages):
- Task 5: Ruling: The statement page uses `GET /api/accounts/{id}/entries`, which is always available, not Reporting. The reconciliation page shows "Phase 2 is not deployed" when the gateway answers 503. Cost if wrong: the statement page does not show the MongoDB read model.
- Task 5: Ruling: One hand-written stylesheet pass in `wwwroot/app.css` (no framework, no package), because the README shows screenshots of the UI. Cost if wrong: about 100 lines of CSS outside the plan's file list.
- Task 5: Ruling: An `/access-denied` page and the cookie option `AccessDeniedPath`, so a signed-in user without the role sees a clear message instead of a 404. The role gate stays cosmetic and server-enforced. Cost if wrong: one extra page.

Task 6 (deployment and README):
- Task 6: Ruling: Compose service `web` sits behind profile `ui` on host port 5100. In the Helm chart `services.web` is gated by `ui.enabled`, default `false`, through the same helper that gates `phase2.enabled`; NodePort 30510; the kind cluster always maps host port 5100. `kind-deploy` builds and loads the web image only with `ui.enabled=true`. The hosted `kind` job is unchanged; the `images` job builds and scans the web image. Cost if wrong: a reviewer must pass `--set ui.enabled=true` to see the UI on kind.
- Task 6: Ruling: Data protection keys stay at the default, inside the container. A new container ends every session and users log in again. Documented in the README and `docs/kubernetes.md`; no key store. Cost if wrong: sessions are lost when the web pod is replaced.
- Task 6: Ruling: The README demo script starts with `shop` opening a merchant wallet and copying the payment link, because the backend has no merchant lookup. Then `alice` tops up and pays, and `shop` captures and refunds. Cost if wrong: README wording.

Final review and audit:
- Final: Ruling: After a session ends, no code running in a circuit navigates. `ApiPageBase` shows the "Log in again" problem instead. This reverses the Task 2 ruling that redirected to login with a forced load. The audit showed that the forced navigation could replace a pending logout navigation, and in a narrow case sign the user in again silently through the live SSO session. Cost if wrong: one extra click when a session ends mid-page.
- Final: Ruling: A logout request without a session is redirected home before the antiforgery check; a request with a session still needs a valid antiforgery token. Cost if wrong: none found; an anonymous logout changes nothing.
- Final: Ruling: The realm client `ledgerline-web` has the exact redirect URI `http://localhost:5100/signin-oidc` and the post-logout URI `http://localhost:5100/signout-callback-oidc` instead of the wildcard `http://localhost:5100/*`, in both realm copies. The handoff forbade realm changes; the owner lifted that for this item on 2026-11-30. Cost if wrong: login or logout fails with an invalid redirect URI on a fresh import; a one-line revert.
- Final: Ruling: The fix wave also corrected the port list in the header comments of `scripts/kind-up.sh` and `scripts/kind-up.ps1`. Cost if wrong: two comment lines.
- Final: Ruling: The re-review of the fix wave and the audit ran at the same time, both read-only. Cost if wrong: the audit read a state one small fix behind; its findings were fixed and re-reviewed afterwards.

## Deferred minor findings

- A missing `expires_in` at sign-in becomes "expired now", which means one refresh per request. Bounded; Keycloak always sends it.
- Sign-in, principal validation and logout wiring have no test-server test. They were verified in a browser against Compose and kind.
- The cookie keeps the tokens from sign-in and is not rewritten after a refresh. After a server restart the re-seed may post a rotated refresh token, and the user logs in again.
- The refresh timeout test passes slowly instead of failing if the `TimeProvider` wiring regresses.
- Some logout and store tests are characterization tests that pass on the old code too; a failed refresh that overlaps a logout has no dedicated test.
- `LedgerlineApiTests.Client()` does not dispose its provider and scope.
- `WaitForRefundAsync` reads only the first page of refunds (20). More than 20 newer refunds would poll to the 30 second limit.
- `MerchantPaymentsPageTests.cs` is large, and some body assertions repeat `MerchantApiTests`.
- Signed numbers in the velocity rule fields are stopped in the browser, not by the API, consistent with the amount parser.
- The admin link assertion is repeated in two layout tests.
- `ApiPageBase.GuardAsync` clears `Busy` when a superseded load ends. Harmless with the load generation counter.
- The 404 hint for a just-opened wallet would also show if the wallet list request answered 404.
- The reconciliation page shows "Phase 2 is not deployed" for any 503, including a transient one while Phase 2 runs.
- `PaymentPoller` stops on a 429. The gateway's rate limit is far above what a polling page sends.
- Pages prerender, so a list is fetched twice on a first load.
- Logout on an app session that already ended goes home without ending the Keycloak SSO session, so a later login may sign in silently while that session lives.

## Open owner items

- The UI serves plain HTTP on localhost with one replica, container-local data protection keys and an in-memory token store. These are stated limits of a demo client, not a production design.
- `docs/kubernetes.md` and the README say the session tokens live in the memory of the web process. The tokens are also inside the encrypted session cookie, which both files now state; the older sentences were left as they were.
- The open items of [M5 decisions](m5-decisions.md), [M4 decisions](m4-decisions.md) and [M3 decisions](m3-decisions.md) are unchanged by M6.
