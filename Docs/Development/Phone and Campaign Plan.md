# Borough Drive: Phone and Campaign Plan

Design spec, read against `main` `5ac57af` (ALPHA 1.23.3). **[W# ✔]** = decided by Wade on 2026-11-30 (section 8). Money, fines, timers, tier thresholds and offer rules belong to [the economy plan](<Economy and Progression Plan.md>). Tiers: **Rookie → Courier → Driver → Pro → Elite**. Modes: **Campaign** (chapters), **Free play** (economy, no chapters, any area), **Sandbox** (no economy).

## 1. What the code does today (constraints on the build)

| Fact on `main` | Consequence |
|---|---|
| The dispatch board is a 576-wide left sheet on a 1440×810 reference canvas with frosted glass and one focus list (`DriverCareer.Menu.cs`) | The phone is this sheet with more pages. No second menu system |
| Opening it zeroes car input and sets the handbrake (`DriveCar.Update`); on-foot input stops too. The shift clock keeps running | Opening at speed uses the glance card **[W2 ✔]** |
| It hides the whole driving HUD and minimap | Phone header must carry time, balance and police state |
| Keyboard gets mouse and keys 1–3 only; no arrow, Enter or Esc navigation | Add in the first phone version |
| Free instant repair (R / North), vehicle spawn, model change, tuning, super speed, immunity and map teleport work during a shift | Campaign and Free play: R is roadside repair at 1.5× the shop price (pause-menu Repair too). Every other cheat is Sandbox-only; owned upgrades stay adjustable. R is free only in Sandbox **[W6 ✔]** |
| Receipts are cleared each morning; only a text report survives | Bank needs a stored ledger |
| There is **no incident log**. One police case per driver is overwritten | News needs a new capped incident record first |
| A car hitting a pedestrian is not reported to the career with a responsible driver | EMS needs that injury event first |
| One rating (last 6 reviews); no reputation points or tiers | Add the economy plan's single reputation per player **[W4 ✔]** |
| Host sends the guest the career view as one packet; over 64,000 bytes it is silently not sent. Peer protocol is 33 | Cap every new list; measure the packet; bump the protocol |
| World job marker shows only within 80 m and disappears on compact HUD; maps show only route end, pin and friend | Marker pass in section 4 |

## 2. Phone shell

**Opening.** Same binding as today: **J** / **D-pad Left**. Hold D-pad Left and F2 still toggle compact HUD. No new button.

| Situation | Press once | Notes |
|---|---|---|
| Parked or under walking pace | Full phone | As today: car holds on handbrake |
| Driving faster | **Glance card** (bottom, car stays controllable) | Next stop, deadline, latest alert. Press again for full phone **[W2 ✔]** |
| On foot | Full phone | Player stands still. Walking with phone out: later |
| Passenger seat | Full phone | Never touches the driver's controls |
| Flying | Glance card only | Full phone would freeze flight input |
| Pursuit | Full phone, Jobs shows Surrender | Offers stay paused |

- The glance card is read-only and hides itself after a few seconds.
- **No pause, ever**, solo or multiplayer. The Esc/Menu pause stays a separate screen and still pauses solo.
- **Auto-close** to the street on: damage to the player or car, a police stop or pursuit starting, a passenger asking out. The alert shows on the HUD.
- **Look [W1 ✔]:** the 576-wide sheet styled as a phone, with a status bar and bottom app dock.

**Layout, top to bottom:** status bar (day/time · balance · police chip) → app title, tier, reputation points and rating → page body → footer actions → app dock (only unlocked apps; in Campaign one locked "next" tile showing the tier that opens it).

**Open target.** J lands on **Jobs** with the first offer focused, so J → Down → A still accepts. It lands on another app only for a ringing call or an open EMS obligation.

| Action | Controller | Keyboard / mouse |
|---|---|---|
| Open / glance | D-pad Left | J |
| Switch app | LB / RB | Q / E, click dock |
| Move focus | D-pad or left stick | Arrows or WASD |
| Select | A | Enter, click |
| Quick accept offer | — | 1 / 2 / 3 |
| Back one page, then close | B | Esc or Backspace |
| Close from anywhere | D-pad Left | J |
| Scroll long page | Right stick | Wheel |
| Surrender | Focus row, A | K |

- Reuse `BoroughPad` (repeat, glyphs, Cross/Circle), the focus fill and gold edge, and key-based focus restore. Grids use left/right; today's list treats both axes as one.
- Update `BoroughPad.Glyph`, the Driver career bindings page, and `ControllerJourneyCheck` state (current app, page, focus).

**Readability**
- Phone text floor 15 reference px (≈40 px at 4K, ≈13 px at 720p). Today's floor is 13. Rows at least 44 high.
- Three offers or five list rows per page; page, don't shrink. Truncate long street names to two lines.
- Check 1280×720, 1920×1080, 3840×2160, 960×540 and 1920×800.
- Compact HUD: "J Dispatch" becomes "J Phone · 2" when unread. Expanded HUD adds the sender line.
- Clean HUD mode: phone still opens; only police and EMS alerts appear unasked.
- One banner at a time, in priority: police > passenger distress > EMS obligation > job events > bank > texts > news.

## 3. Apps, in build order

The **dealership (Phase 3) ships before calls (Phase 4)** because tow needs a repair destination **[W3 ✔]**.

| # | App | Phase | Minimum version | Later |
|---|---|---|---|---|
| 1 | **Jobs: Food** | 2 | Today's board inside the shell, plus tier and reputation | Offer route preview on a map |
| 1 | **Jobs: Packages** | 2 | Pickup at depot or shop, cargo condition 0–100, door handoff | Multi-parcel runs |
| 1 | **Jobs: Rides** | 2 | Today's rides, tagged as the Rides app | Premium rides, VIP fares |
| 2 | **Bank** | 2 | Balance, today's lines, past day totals, previous report | Bills, debt, insurance choice (Phase 3) |
| 3 | **Garage** (dealer) | 3 | Owned cars, condition, buy from a short list, collect at the lot; "Route to repair" | Used cars, upgrades, sell |
| 4 | **Phone: Tow** | 4 | One button when disabled or stuck; quote, confirm, car moves to garage | Visible tow truck |
| 4 | **Phone: EMS** | 4 | Call button, obligation countdown, outcome receipt | Visible ambulance and crew |
| 5 | **Camera** | 4 | Aim, zoom, shutter, save PNG to a local folder | Photo jobs, gallery |
| 6 | **News** | 4 | Last 10 items from incident records | Business stories, billboard tie-ins |
| 7 | **Texts** | 6 | Contact threads, scripted triggers, at most two canned replies | Optional side requests |

### 3.1 Screen flows

| App | Flow |
|---|---|
| Jobs | One list of 3 offers drawn from unlocked apps, each tagged Food / Packages / Rides, with time left → A accepts, closes, routes. Active jobs below → A routes |
| Bank | Balance → Today (receipt lines) → History (day totals) → line detail. Phase 3: Due → Pay now |
| Garage | My cars → car → condition / route to repair. Dealer → model → price → Confirm → pickup marker |
| Tow | Reason → quote and destination → Confirm → fade → arrive at garage; active jobs ruled below |
| EMS | Call EMS (countdown shown) → confirms location → "Help is on the way" → receipt in Bank |
| Camera | Full-screen view, HUD hidden → RT / LMB shutter → LT / RMB zoom → B / Esc back |
| News | Headline list → item (street, time, outcome) |
| Texts | Contacts → thread → reply A or B |

### 3.2 Rules each app needs
- **Unlocking (Campaign only) [W5 ✔]:** Rookie Food · Courier Packages · Driver Rides and fragile packages · Pro premium rides · Elite VIP fares. Free play and existing saves keep every app; tiers there still gate premium rides, VIP fares, dealer financing and the House home. Rating gates follow the economy plan.
- **Reputation [W4 ✔]:** one per player across all apps. Tiers and apps never drop.
- **Stacking and offer mix:** follow the economy plan (stack sizes, one list of three offer slots). Rides never stack; no food/parcel mixing in v1.
- **Offer expiry:** each row counts down the economy plan's offer lifetime (90 real seconds) and is replaced in place. A replacement must not inherit a press: ignore Select on that row for half a second and keep focus on its slot.
- **Cargo:** packages and food show the economy plan's condition meter on the job row; it is fed by `ReportImpact` severity.
- **Bank:** ledger entry = day, time, category, label, cents. Keep the last 7 days of lines and older totals. Debt shows with days to the next bill.
- **EMS obligation:** the host opens it for the responsible driver when a pedestrian is injured by the economy plan's thresholds (5 m/s contact, low health or death). Banner with countdown for the **EMS call window** (120 real seconds, not paused by police stops); call from the phone anywhere. A timely call costs only the response fee. A miss posts the fee, the **missed-call fine** and the reputation loss as one entry, and starts the downgrade for the rest of that shift plus 2 more: no premium offers, low-tip customers **[W7 ✔]**. It replaces any "leaving the scene" charge. Either player may call; blame stays with the driver. A witness calling does not clear it. A police citation, if the case produces one, is a separate line.
- **Tow:** available when disabled, wrecked, rolled or stuck. **R repairs only a car that still runs**; a disabled or wrecked car must be towed. If costs ship before the Tow app, the disabled-car prompt performs the tow. Price and credit floor follow the economy plan; debt never leaves anyone stranded. Food aboard is cancelled or late; a rider leaves with the existing wreck-exit outcome.
- **Camera:** local to the player, time keeps running, closes on damage.
- **News:** record = id, day, time, district, street, kind, severity, outcome. Cap 20. Templates use street names and "a driver"; no real business or person names **[W8 ✔]**.

## 4. One marker language

Shape says what it is, colour says state; colour is never the only cue. Same symbol in world, minimap, full map and phone row.

| Marker | Shape | Colour | World | Minimap / full map |
|---|---|---|---|---|
| Pickup | Circle, up arrow | Seafoam | Icon + distance; label near | Always for accepted jobs; clamped to edge |
| Drop-off | Square, down arrow | Gold | Same | Same |
| Offer (not accepted) | Hollow circle | Pale | None | Only while its row is focused |
| Second stacked job | Same, small "2", dimmed | As type | None until focused | Shown |
| Home | House | Paper | Within 40 m | Full map; minimap when close or routed |
| Repair / dealer | Wrench / car | Paper | Within 40 m or routed | Full map; routed on minimap |
| Hospital / EMS scene | Cross | Red | Scene while obligation open | Scene shown |
| Police unit | Shield | Amber; flashing in pursuit | No floating icon (car is visible) | Only units signalling or chasing you or your car-mate |
| Search area | Dashed circle | Amber | None | Centred on last sighting, never live position |
| Friend | Dot with "F" | Cyan (existing) | Existing presence | Always, clamped |
| Waypoint | Flag | White (moved off route teal) | None | Existing pin |

- World label: `symbol  distance` → within 5 m, the existing action prompt (`Y Door handoff`, etc.).
- Off-screen focused stop gets an edge arrow. Only the focused job shows far away.
- Show job and police markers on compact HUD; Clean mode keeps the focused one only.
- Draw from one marker list owned by the career, read by both `MarkerText` and `DriveHud` map drawing. Add the new symbols to the map icon atlas.

## 5. Multiplayer (two players)

| Item | Owner | Each phone shows |
|---|---|---|
| Offers, accept, handoff, payout | Host | Own offers and jobs; helper sees the shared food or parcel stop |
| Balance, ledger, rating, reputation, tier, downgrade, owned cars | Host, per account | Own only |
| EMS obligation, fines, police | Host | Both see the target; only the responsible driver pays |
| Tow | Host | Car's driver confirms; a passenger gets a notice first |
| Purchases | Host checks funds | Buyer's own garage |
| News | Host | Same feed |
| Texts and story flags | Host's campaign | Host gets the thread; guest is a visitor, read-only, earning in the host save **[W9 ✔]** |
| Phone open, tab, focus, glance, photos | Local | Not sent |

- New actions use the existing request form (key, action, id), checked on the host for ownership, state and funds. Guest never changes money locally.
- Buttons show "Sending…" until the host view confirms; no optimistic balance.
- Send history (ledger, news, texts) only when changed or requested, to stay under the packet limit.
- Guest progress lives in the host's save, as accounts do now. Carrying a guest between hosts is out of scope for v1.
- Disconnect closes pending guest actions; obligations stay on the guest's account in the host save.

## 6. Campaign on Downtown Frederick

A shift is about 40 real minutes (9:00 AM–5:00 AM at the current clock rate). So chapters unlock on **tier and milestones**, checked each morning, with earliest days only as pacing. No cutscenes: texts, news, the receipt and new places carry the story.

**Contacts (working names, all fictional; short dry texts) [W10 ✔]:** Dee (dispatcher), Marco (garage and tow), June (landlord at home base), Priya (dealer), Sam (regular rider).

Each chapter opens when its own gate is met, so Bills may arrive before or after Chapter 4.

| Ch. | Opens when | Unlocks | Hook (texts) | Goal shown |
|---|---|---|---|---|
| 1 First shift | New campaign (Rookie) | Home base, Food, Bank, starter car | Dee: "Three orders. Don't be late." June: when rent is due | Reach Courier |
| 2 Word gets round | Courier | Packages, repair shop | Marco after first damage: where to bring it | Reach Driver |
| 3 Bills | Day before the first weekly bill (Phase 3) | Bill screen, soft debt, insurance, dealer | June on due or missed; Priya sends a first offer | Clear the week or carry debt knowingly |
| 4 People, not parcels | Driver | Rides, fragile packages, dealer financing | Sam books a first ride; later requests by preference | Reach Pro |
| 5 When it goes wrong | Pro | Premium rides, News, Camera, guided EMS and tow | Dee explains the call rule; news reports the street's incidents | Reach Elite |
| 6 Own the district | Elite: **campaign complete** | VIP fares; play continues | Contacts reference your record | — |

- EMS and tow work from Chapter 1 if an incident needs them; Chapter 5 only adds the guided introduction. Never fine for a button the player lacks.
- Reactive texts (limit one per contact per day): first citation, missed EMS, downgrade ended, tier up, debt, wreck, five-star run.
- Setbacks never end the campaign. Missed bills are pure soft debt with **no repossession**; a playable Food shift always remains.

### 6.1 Modes and free play

| Mode | Economy | App unlocks | Repair (R) | Other cheats | Save **[W11 ✔]** |
|---|---|---|---|---|---|
| Campaign (Frederick) | Yes, with chapters | By tier | 1.5× shop price | Locked | Campaign slot |
| Free play (any shipped or generated area) | Yes, no chapters | All | 1.5× shop price | Locked | Free play slot; today's `shift.json` moves here |
| Sandbox | None | Phone shows Camera only | Free | Available | None needed |

Today's Missions / Sandbox toggle becomes a three-way choice, picked by the host.

| Carries between free-play areas | Stays with the area | Never crosses slots |
|---|---|---|
| Balance, debt, ledger | Home base and parked car position | Campaign chapter and story flags |
| Reputation, tier, downgrade | Dealer, garage, depot placement | Campaign balance, reputation and cars |
| Owned cars, condition, home tier | News and incident records | |
| Day and clock | Active jobs (resume on return, as today) | |

- Travelling moves the owned car to that area's home base.
- Missing data: one shared picker chooses a reachable fallback building for home, repair, dealer and depot, each labelled with a generic fictional name. If a job type has no valid stops, the Jobs page says why.
- Jobs are offered in whichever district is loaded, as today; the home base does not restrict them.
- An existing save moves to Free play with its balance and rating, 0 reputation points and every app.
- No ambulance origin or hospital: EMS still works with an off-map arrival.

## 7. Frederick polish the campaign needs

District is 1,200 × 960 m. Coordinates below are metres from the origin (x east, z north), from OSM centroids; verify reachability in game.

| Need | Source in district | Plan |
|---|---|---|
| Home base | Any reachable house | Fictional apartment building (the economy plan's starting home), own curb and parking space, near a south-end residential street |
| Depot | Post Office area (365, 7) | Fictional parcel depot storefront nearby with a loading curb |
| Passenger hub | MARC station (490, −283) | Taxi curb; recurring fares |
| EMS origin | Fire stations (−141, −108), (−58, −215) | Ambulance departs the nearer one; transport leaves the district (**no hospital inside**) |
| Police | Police Department (298, −290) | Impound and release point |
| Repair / tow drop | **None inside** (the one mapped repair shop is outside) | Fictional garage on a fallback building with a wide curb |
| Dealer | **None** | Fictional lot, 3–5 drivable display cars (depends on the drivable parked-car work) |
| Parking landmarks | Carroll Creek (121, −88), W. Patrick (−243, −62), Court St (−87, −70), Church St (85, 186), All Saints (306, −244) | Signed entrances; useful meeting points |

- **Adverts [W12 ✔]:** the extract maps no billboards, and large ones suit a historic downtown poorly. Use painted wall ads, window posters, A-frames and van wraps, plus 2–3 billboards at district edges. All for fictional in-game businesses, from one atlas; text changes by chapter later.
- Signage: building signs for home, garage, dealer, depot, readable from a moving car. Add through the existing sign bake (`MapSource/bake_signs.py`), then carry into the generator.
- Check each service curb against one-way routing, stopping clearance and the walking mesh.

## 8. Decisions

| # | Topic | ✔ Decided 2026-11-30 |
|---|---|---|
| W1 | Phone shape | ✔ Wide sheet styled as a phone, bottom dock |
| W2 | Opening while moving | ✔ Glance card; second press opens and stops |
| W3 | Build order | ✔ Dealer and repair before EMS and tow |
| W4 | Reputation | ✔ The economy plan's single reputation; tiers and apps never drop |
| W5 | App gating | ✔ Campaign only; Free play and existing saves keep every app |
| W6 | Repair and cheats | ✔ R costs 1.5× shop price in Campaign and Free play, free in Sandbox; other cheats Sandbox-only |
| W7 | Missed EMS | ✔ Fine plus 2-shift downgrade (no premium offers, low tips); itemised apart from the police citation |
| W8 | Real business names | ✔ Real shops may stay as job stops; none in news, adverts, characters or bad outcomes |
| W9 | Guest in campaign | ✔ Visitor: earns in host save, no own story |
| W10 | Contacts and tone | ✔ Five fictional contacts, short dry texts |
| W11 | Modes and saves | ✔ Campaign, Free play, Sandbox; separate Campaign and Free play saves |
| W12 | Billboards | ✔ Small-format ads downtown, few billboards at edges |

Also decided 2026-11-30: no repossession; missed bills are pure soft debt.

## 9. Minimum first version and acceptance

**Phone v1 (start of Phase 2):** sheet restyled with status bar and dock · glance card · Jobs (today's food and ride offers, tagged by app) · Bank with stored ledger · tier and reputation display · full controller and keyboard navigation · pickup/drop-off markers · guest parity. **Packages** follow as the next slice. No new calls, dealer, camera, news or texts.

Accept v1 when: J → Down → A still takes an offer; every action works pad-only and keyboard-only; opening at speed does not stop the car on the first press; a police stop closes the phone; an existing save loads into Free play with every app, balance and rating intact; a new Campaign offers only Food until Courier; host and guest see their own balances after accept and settle; the 5 resolutions pass; the career packet stays under its limit after 7 full days.

Accept the later phases when:
- R charges 1.5× the shop price in Campaign and Free play and is free in Sandbox (Phase 3).
- Spawn, model change, free tuning, super speed, immunity and teleport are unavailable outside Sandbox.
- A bad week never drops a tier or removes an app, and an unpaid bill never takes the car.
- A missed EMS call posts one EMS entry, any police citation on its own line, and removes premium offers for the rest of that shift plus 2 more; a timely call charges only the response fee (Phase 4).
- An offer left for 90 real seconds is replaced, and a press during the swap accepts nothing (Phase 2).
- A disabled car cannot be fixed with R in Campaign or Free play (Phase 3).

## 10. Open items

All design questions from earlier drafts are settled above (recommendations applied 2026-11-30). Left for the build:

- Walking with the phone out is deferred.
- Test the phone on a physical controller.
- Verify the Frederick service sites in game.
