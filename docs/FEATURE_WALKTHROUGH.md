# Feature walkthrough

## Section 1: Features 18, 19, 20

### 18: Post approval and visual annotations

Create a draft with a caption, approved asset and optional SKU tags. Submit it for review. As Owner, click the image and add a note. Unresolved notes block approval. Resolve them and approve, or request changes with written feedback. Requested changes return the post to Draft. Approved posts cannot be edited. Approval history and percentage-based image markers are retained.

Implementation: `ApprovalService`, `ApprovalsController`, `Views/Approvals`, `Feature18Tests`.

### 19: Calendar and stock synchronization

Schedule an approved post using Bangladesh time. Drag it to another day or use the scheduling form. A SKU at or below its safety threshold blocks scheduling. The worker rechecks stock and approval when the post is due, placing blocked posts on Hold. Restore stock through the teammate's inventory feature and reschedule. Cancellation returns the post to Approved.

Publishing is a local simulation, with `simulated-` IDs. The database stores schedules; the background worker checks them every 30 seconds while the app runs and catches up after restart. It replaces the proposed Hangfire setup for this local build. The calendar uses local JavaScript, not a CDN.

Implementation: `SchedulingService`, `SimulatedPublisher`, `CalendarController`, `MarketingWorker`, `Views/Calendar`, `calendar.js`, `Feature19Tests`.

### 20: Assets and brand kit validation

As Owner, save a brand kit: palette, RGB tolerance, minimum resolution, fonts and optional logo. Upload PNG/JPEG/WebP images up to 8 MB and 40 megapixels. The resolution must meet the minimum, and at least 60% of sampled opaque pixels must match the palette within the configured distance. Failed uploads remain visible with reasons and cannot be selected for new drafts. Select a previous latest asset to upload a new version. TTF/OTF fonts can also be stored. Recheck existing images after changing the kit.

Checks do not inspect typography inside images or use AI. Files are served through authorized, tenant-filtered routes.

Implementation: `AssetService`, `BrandComplianceChecker`, `AssetsController`, `Views/Assets`, `Feature20Tests`.

## Section 2: Features 21, 22, 23

### 21: Campaign attribution and coupons

Create a campaign, then a fixed or percentage coupon with expiry, minimum order amount and overall/per-phone limits. Generate a tracked link with source, medium and creative tags. Visiting it records a click and sets a protected 30-day attribution cookie. In the campaign screen, apply the coupon/link to an existing pending order. Money and usage counters change in one transaction. Stacking, duplicate redemption and mismatched campaigns are rejected. Local and +880 phone formats are normalized.

Cancelled orders do not automatically release coupon usage; that requires an explicit cancellation policy in the team's order service. Automatic chat attribution requires the inbox integration. The local landing page is a demonstration, not a full checkout.

Implementation: `CampaignService`, `CampaignsController`, `Views/Campaigns`, `Feature21Tests`.

### 22: Net realized ROI

Filter by Bangladesh date range and campaign. Revenue includes only Settled orders with a settlement timestamp in range. Order totals include delivery charged to customers and subtract discounts. Costs use saved item costs, applied matched courier settlement fees (or shipment charge fallback), return losses and ad spend. Return cases are authoritative; order-level loss is a fallback to avoid double counting. Non-settled returned orders can still contribute losses. Missing recorded fees contribute zero.

ROI = (revenue - product costs - courier fees - return losses - ad spend) / ad spend × 100. Zero spend displays N/A. Enter ad spend or import CSV with header `Date,CampaignId,Platform,CreativeKey,Amount`. Dates use yyyy-MM-dd. Imports validate all rows before saving and skip exact repeated import rows. Export the filtered report to CSV or an actual PDF.

Implementation: `RoiCalculator`, `DashboardController`, `Views/Dashboard`, `Feature22Tests`.

### 23: Creative fatigue

Enter four consecutive completed Monday-based weeks. The first two form a weighted cost/order and order/click baseline. Each of the following two weeks must meet both the cost-rise and conversion-drop thresholds. Partial weeks, gaps and unusable baselines do not trigger alerts. Positive spending and clicks with zero orders count as deterioration; undefined cost/order displays “No orders”. Rechecks do not duplicate alerts for the same creative/week. Acknowledge or resolve alerts; Owner can change thresholds. Correcting data that no longer meets the rule resolves that week's alert.

Notifications stay inside the app. Weekly performance spend is separate from the financial ad-spend ledger, so entering weekly totals does not duplicate ROI expenses.

Implementation: `FatigueDetector`, `AlertsController`, `Views/Alerts`, `Feature23Tests`.

## Section 3: Features 1, 10, 17, 25

### 1: Unified social inbox

Sign in as Owner (or Moderator) and open **Unified inbox**. Messenger, Instagram and WhatsApp chats for the shop appear in one list, newest first, with unread counts. Filter by channel or status, or search by name or phone. Opening a chat marks its incoming messages as seen. Reply, assign the chat to a staff member, or close it. Replying sets the chat to Pending (waiting for the customer); any new incoming message reopens it.

Facebook comments are listed separately. **Reply privately** turns a comment into a Messenger chat (one per comment) and **Hide from page** toggles visibility.

From a chat, **Create pending order** opens an order with the customer's name, Bangladeshi mobile number (local or +880 formats), address, district/thana, product and quantity. It checks available stock, then creates the order through Feature 2's `OrderService` (same order numbers, customer matching and pricing as the Orders page) and links it to the conversation, with the chosen payment method and a history note naming the chat. If the chat arrived through a Messenger `ref` that matches a Feature 21 tracked link, the order is credited to that campaign. Confirmation, stock reservation and payment remain with Features 4 and 5.

Connecting real pages needs Meta and WhatsApp credentials, so the local demo uses the **Message simulator**. It goes through the same ingest path as a webhook: a repeated message ID is stored once, a known phone number is matched to the existing customer, and channels are created on first contact.

Implementation: `InboxService`, `InboxController`, `Views/Inbox`, `CommerceDemoSeeder`, `Feature1Tests`.
### 10: Customer tracking portal

Open **Customer tracking** (Owner, Moderator or Warehouse clerk). Choose a shipment and click **Generate tracking link**. The full link is shown once to copy into an SMS or chat; only its SHA-256 hash is stored. Generating a new link revokes the previous one, and any link can be revoked by hand.

The customer opens `/t/{token}` without signing in. The page uses the shop's name, first brand-kit colour and approved logo. It shows the order number, a masked first name ("Nusrat J."), district, courier, consignment ID, items, cash to collect for COD orders, and the dated courier timeline in Bangladesh time. It never shows the full address or phone number. Responses are marked `no-store`, `noindex` and `no-referrer`. Invalid, revoked and expired links all show the same "not available" page, so the page reveals nothing about which links exist. A link stops working the configured number of days (default 14) after the parcel is delivered, returned or cancelled.

Staff can add courier updates by hand for the demo. Status only moves forward (Booked → Picked up → In transit → Delivered, or Returned/Cancelled), and final states cannot change. Courier webhooks and polling would call the same `TrackingService.AddEvent`. Order status remains owned by Feature 5.

Demo link: `http://localhost:5071/t/DemoTrackingLink_000000000000001`.

Implementation: `TrackingService`, `TrackingController`, `Views/Tracking`, `CommerceDemoSeeder`, `Feature10Tests`.
### 17: Social post composer

Open **Post composer**. Write a caption, choose Facebook and/or Instagram, select one or more brand-approved images, tag SKUs and optionally pick a campaign. The panel checks the post against each platform's saved rules as you type: caption length, hashtag count, number of images, and each image's aspect ratio (0.8:1 to 1.91:1 by default). Instagram also needs at least one image. A hashtag must contain a letter, so `#1` is not counted; Bangla hashtags are counted. The server repeats every check on save and refuses a post that breaks any rule.

Save as a draft to keep editing, or save and submit to send it to Feature 18 review. Images keep their order. Removing an image that already has a review note is blocked so annotation positions stay meaningful. Submitted posts can no longer be changed here.

Platform limits live in the `PlatformRules` table, so they can be adjusted without code changes.

Implementation: `PostComposer`, `ComposerController`, `Views/Composer`, `Feature17Tests`.
### 25: AI business coach

Open **Business coach** (any signed-in user; the profile belongs to the person, not the shop). Enter the product idea, starting budget, weekly hours, skills, devices, trade-licence status and coach language (Bangla or English). Fixed rules (version 1) then produce:

- **Readiness verdict.** *Fix these first* if the budget is under BDT 5,000, there are under 5 hours a week, or no device is listed. *Start smaller* if the budget is under BDT 20,000 or there are under 10 hours. Otherwise *Ready to start*. The reasons are shown.
- **Budget split** (stock / packaging / delivery reserve / boosting / branding): 50/8/12/20/10 for Ready, 60/8/12/15/5 for Start smaller, 70/10/15/5/0 for Fix first. Amounts are whole taka; rounding leftovers go to stock, so the lines always add up to the budget.
- **Four-week roadmap** linked to BikriBoost features (products 16, brand kit 20, composer 17, calendar 19, inbox 1, campaigns 21 when there is an ad budget, tracking 10, ROI 22), plus a trade-licence step when needed. Steps can be ticked off.

Saving the profile again recalculates the plan and keeps the chat. In **Ask the coach**, the AI receives the profile and plan and explains them. It is told not to change the verdict or the amounts. Each person can ask 30 questions a day. If no API key is configured, the call fails, or the reply is declined, the answer is a plan summary marked *plan summary* (`IsFallback`).

The AI uses the Claude API (`claude-opus-5-5` by default, low effort, with server-side refusal fallback). To connect it, store the key in user secrets, never in `appsettings` or source:

```powershell
.\.tools\dotnet\dotnet.exe user-secrets set "Coach:ApiKey" "<your key>" --project .\BikriBoost.Web
```

`ANTHROPIC_API_KEY` in the environment also works. Optional settings: `Coach:Model`, and `Coach:Enabled=false` to turn the AI off. Restart the app after changing them.

Implementation: `CoachRules`, `CoachService`, `ClaudeCoachModel`, `CoachController`, `Views/Coach`, `Feature25Tests`.
## Teammate integration points

- Features 16/5 own inventory and order transitions. These features read stock and do not introduce a second stock editor or settlement path.
- Feature 17 creates Post/PostMedia/PostTarget records and hands drafts to the Feature 18 approval service.
- Features 2/3 can call `CampaignService.Attribute` before confirmation, enforcing the same merchant boundary.
- Feature 1 creates Pending orders through Feature 2's `OrderService` and links them to their conversation; Features 4/5 confirm, reserve stock and take payment.
- Features 9/11 supply settlement, courier and return-loss data for ROI.
- The existing four roles have no Manager role, so only Owner approves posts.
- Sensitive mutations use serializable transactions. Existing status/counter columns are EF concurrency tokens. Public tracked links are the deliberate exception to tenant filters, keyed by random codes and exposing public campaign labels only.
