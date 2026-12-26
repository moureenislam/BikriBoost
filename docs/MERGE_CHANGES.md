# What the merge changed and what it did not

This compares `main` before the merge (commit `a35cca5`, 21 December 2026) with `main` after it
(27 December 2026). In total, 56 files were added, 12 existing files were edited and none were deleted.

To check it yourself:

```
git diff --stat a35cca5 01199b2
```

## Not changed

- **Existing feature code.** No existing controller, service or feature page was edited. This covers
  features 2, 4, 5, 6, 7, 9, 11–16 and 18–23.
- **Database.** No entity, migration or `AppDbContext` change.
- **Existing unit tests.** None were edited.
- **Commit history.** Moureen's and Amirah's commits are unchanged.

## Added: new features

Each feature has its own controller, service, view models, pages and tests.

| # | Feature | Committed by | Main files |
|---|---|---|---|
| 1 | Unified social inbox | Asif | `InboxController`, `InboxService`, `Views/Inbox` |
| 3 | Invoices and pay links | Api | `InvoicesController`, `InvoiceService`, `Views/Invoices` |
| 8 | Courier routing | Api | `CouriersController`, `CourierRecommender`, `Views/Couriers` |
| 10 | Customer tracking portal | Asif | `TrackingController`, `TrackingService`, `Views/Tracking` |
| 17 | Social post composer | Asif | `ComposerController`, `PostComposer`, `Views/Composer` |
| 24 | Verified reviews | Api | `ReviewsController`, `ReviewService`, `Views/Reviews` |
| 25 | AI business coach | Asif | `CoachController`, `CoachService`, `ClaudeCoachModel`, `Views/Coach` |

Also added:

- `CommerceDemoSeeder` and `SalesDemoSeeder`: demo data for the new features.
- `Dockerfile`, `.dockerignore` and `docs/RENDER_HOSTING.md`: for hosting the demo online.

## Edited: shared files

| File | What changed |
|---|---|
| `BikriBoost.Web/Program.cs` | Registers the new services, runs the new demo seeders, lets the demo database file be chosen, and adds a mode for the hosted demo |
| `BikriBoost.Web/BikriBoost.Web.csproj` | Adds packages for the AI coach (Anthropic) and image text (HarfBuzz), Linux libraries for hosting, and a user secrets ID |
| `Views/Shared/_Layout.cshtml` | Adds sidebar links to the new features |
| `Views/Shared/_MarketingLayout.cshtml` | Updates the marketing sidebar so it links to every feature |
| `Views/Home/Index.cshtml` | Adds buttons for the new features |
| `wwwroot/css/marketing.css` | Adds styles for the new pages |
| `wwwroot/js/marketing.js` | Form handling now supports several submit buttons and can show a private link once |
| `Tests/Integration/MarketingWorkflowTests.cs` | Adds the Inbox and Composer pages to an existing test |
| `Start-Demo.ps1` | Adds the `-DatabaseFile` option |
| `scripts/Resolve-DotNet.ps1` | Also looks for the .NET SDK in the project's `.tools` folder |
| `README.md` | Adds download steps and a table of all 25 features |
| `docs/FEATURE_WALKTHROUGH.md` | Explains features 1, 3, 8, 10, 17, 24 and 25 |

## Adjusted to make the features work together

`OrderService` now needs the fraud registry (feature 7) and risk scorer (feature 6). Feature 1 creates
orders through `OrderService`, so `CommerceDemoSeeder` and `Feature1Tests` were updated to pass them in.
`OrderService` itself was not changed by the merge.

## Changed after the merge

These fixes are not part of the comparison above.

- `PaymentVerificationService.ConfirmAsync` (feature 4): a payment confirmed after dispatch now lowers the
  cash the courier collects, and payments can't be confirmed on Cancelled, Returned or Settled orders.
- `PaymentVerificationTests`: tests for both rules, and for refusing an advance request after dispatch.
- `docs/Viva_Notes_Features_2_5_4.md`: updated to match.

## Testing the merge

All 278 automated tests passed on 27 December 2026. The rest of the merge work after that was documentation only.
The demo was also run from a fresh download using SQLite, and each feature's main page opened.
The merged version has not been tested on MariaDB/XAMPP.
