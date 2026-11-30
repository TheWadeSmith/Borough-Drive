# Borough Drive driver career

## The shift

Work one dispatch board for restaurant deliveries and passenger rides. Each offer shows the pickup, destination, base pay, and estimated time. Build the estimate from the drivable route and allow time for pickup and handoff. Completing a job faster earns a smoothly increasing time bonus. The shift receipt shows base pay, time bonus, customer tip, and any citation as separate amounts.

Food orders originate at real restaurants identified in the district data and end at a reachable house or residential entrance. A nearby second order can be added if the driver likes the price and deadlines. Passenger jobs use reachable pickup and drop-off curbs. Riders have preferences such as punctuality, comfort, or being dropped on the correct side of the street. Apply the same placement rules to shipped and generated areas. Offer whichever job types the local data supports.

Recent reviews influence the mix of future offers. Low ratings bring more budget riders, some of whom are still profitable on short routes. A run of good jobs restores access to better tippers. Each review names something the customer experienced. A light scrape gets some forgiveness. A serious collision caused by the driver counts, while being rear-ended at a standstill should carry no rating penalty.

## Witnesses and dispatch

Give each reportable incident a location, time, severity, and responsible actor where known. A pedestrian might react to a minor scrape and carry on. A witness who sees a serious collision or an attack may move to safety, take out a phone, and call. A passenger can report what happened in their own car. A patrol can act on an incident it sees directly. Give each witness a stable chance of calling. A single light bump earns no police response. Distinct dangerous incidents add up for the responsible driver, and that history fades with time.

Record what each witness actually perceived. Someone who only hears a loud impact can report a location. Someone who sees the vehicle involved can add its description. Dispatch merges calls about the same incident. Additional independent accounts can improve identification. Ten calls about one collision still describe one collision. A completed call persists after the witness leaves the area.

Use a marked traffic car for routine patrol. It follows lanes, lights, queues, collisions, boarding and vehicle wear. Dispatch directs that same car during an encounter. A surviving cruiser rejoins a nearby lane afterward. A location-only report sends a unit to investigate. A matching description gives a unit a reason to look closer. Require a credible identification before directing a stop at a particular player. Give the player visible and audible indications of developments they could reasonably notice, including a nearby caller, a marked cruiser, and a clearly addressed stop order. Caption critical audio.

## From a stop to a chase

| Stage | What the player experiences | What resolves it |
|---|---|---|
| Requested stop | A cruiser signals with lights and a short siren. A prompt identifies the intended vehicle, gives the reason, and suggests a reachable stopping place. | Slowing and pulling aside counts as compliance. Accept any suitable nearby spot. In gridlock or on a narrow street, allow a stop in place and let traffic work around it. |
| Roadside stop | Once the car settles, the officer gives a short reason and issues a warning or citation. An ordinary stop should take roughly 10–15 seconds after parking, subject to playtesting. | Release the driver and restore the job route. A first minor offense can end with a warning. |
| Pursuit | Continuing past a reasonable opportunity to stop after a clear warning starts a chase. A confirmed bullet hit on a person immediately starts an armed pursuit of the shooter, including a guest. Bystander calls and traffic-stop warnings are bypassed for that hit. A missed shot follows the witness rules. Add limited backup as danger rises. Nearby traffic yields where street geometry allows. | Officers can fire during pursuit and approach a stopped suspect to make an arrest. The player can stop and surrender in a disabled car or on foot. Surrender or capture ends police fire. If police lose contact, dispatch changes to a time-limited search around the last confirmed sighting. |
| Search and resolution | The HUD clearly distinguishes active pursuit, search, and all-clear. Fresh confirmed sightings can restart pursuit. | A search can expire. Surrender or capture gives one outcome based on severity. Reserve arrest or impound for serious cases. Return the player to the shift with a usable vehicle or an affordable recovery option. |

Use three readable heat levels for a stop request, an active pursuit, and a pursuit with backup. Investigation can occur before the player has heat. Search is a distinct status after pursuit. Cap active police vehicles and have them enter along reachable roads outside the immediate scene. A stalled patrol or invalid curb must have a recovery path on generated maps.

Gunfire wears down ordinary cars and police cruisers. Make the first hits readable through condition loss and visible damage. When accumulated gunfire wrecks a vehicle, show one explosion, handle occupants, and let repair restore the vehicle.

## How police affect a job

The driver should be able to read the entire encounter from the driver's seat. At the initial signal, show who the officer is addressing, the reason, and what the driver can do. For example, “Your vehicle · Reported collision · Pull over when safe.” When the driver yields, acknowledge it immediately with “Stop acknowledged · Delivery timers paused.” Keep the job destination available and restore its route automatically on release.

Start the refusal decision only after the stop order has reached the player and the street offers a genuine opportunity to comply. Braking in a queue, waiting for cross traffic, or inching toward an available curb all count as cooperation. If the car is boxed in, accept a stationary stop where it sits. If a patrol cannot reach that spot, resolve the routine stop from the cruiser. Before escalating a routine stop, give one final, captioned warning. Enter pursuit when the driver then drives on past a usable stopping opportunity or clearly accelerates away. Show “Pursuit · Failed to stop” at that transition.

Keep a routine stop playable during an active fare. Freeze the time-bonus clock when dispatch recognizes compliance, including a genuine slowdown in a queue. Resume it on release. If the driver resumes flight, timing resumes immediately. Limit the allowance to the actual police interaction for that incident. Food remains deliverable, stacked deadlines receive the same allowance, and a passenger can stay aboard.

A chase keeps the clock running and pauses new offers for the pursued driver. A frightened passenger can ask to leave at the next safe stop. A mid-ride exit earns only the completed portion and forfeits the completion bonus. Food can still be delivered if the chase ends in time. Arrest ends the active job. Apply one financial police outcome per incident. A review should describe the ride, and a citation should describe the offense.

Use the same eligible trip time for the ETA, deadlines, and speed bonus. For example, a six-minute delivery containing 20 seconds of recognized cooperation is scored at 5:40. For two bags already aboard, both deadlines receive that same 20-second adjustment exactly once. A cleanly handled stop alone does not lower a passenger's rating. The crash that prompted it can affect comfort if the driver caused it. Show the reason in the review and itemize any fine separately on the shift receipt.

In multiplayer, the host owns reports, responsible drivers, stop acknowledgments, pursuit state, citations, and payouts. Attribute driving offenses to the driver at the time. A passenger can witness an incident or commit an independent offense. A friend doing deliveries across town can continue working. In shared-car play, the passenger can manage orders, carry food, and help the driver locate the stop. Both players see the same police encounter.

## Sound and dialogue

Use ElevenLabs to create curated, locally shipped variations for witness calls, dispatcher acknowledgments, officer instructions, passenger reactions, and short siren cues. Keep critical lines brief and captioned. Prioritize the stop instruction over overlapping passenger chatter. Pick lines based on the actual outcome. A passenger thanking the driver for pulling over and a passenger asking to be let out should feel like different moments.

## First playable shift

Build one district with real restaurant pickups, residential handoffs, passenger fares, a working review history, civilian callers, one patrol, and limited backup. Play the same shift solo and with two clients. Expand once these encounters feel fair and repeatable.

**First playtest — the same block, two choices.** Start with two food orders aboard, a witnessed collision, a downtown queue, and a cruiser requesting a stop. In the first run, slow down, stop in the queue, receive a warning, and deliver both orders. Record the time allowed on each order and confirm the route returns on release. Replay the encounter, wait for the street to clear and the final warning, then drive on. Record the moment pursuit starts and the timers resume. Repeat with a passenger aboard and check that their request to get out, their fare, and their review all agree with what happened. Run the stop with dialogue muted and once with a multiplayer guest driving. A player seeing the encounter for the first time should be able to explain who was stopped, why, and which action started the chase.

- Finish a clean, quick restaurant delivery and verify the time bonus on the receipt.
- Compare a comfortable ride, a player-caused crash, and a ride in which another vehicle hits the stopped player. Check the review explanation and subsequent offer mix.
- Trigger one witnessed collision in a crowd. Verify a visible call, one dispatch incident, and one outcome. Repeat without witnesses or a patrol and check that the player receives no instant heat.
- Have a witness hear a collision without seeing who caused it. Verify investigation without an immediate accusation.
- Pull over on an open street, in a traffic jam, and on a generated street without a usable shoulder. Verify the officer releases the player and the delivery remains viable.
- Ignore a clear stop order, see the pursuit begin, then test voluntary surrender, capture, and a search ending in an all-clear.
- Have the guest cause an incident while the host is doing a separate delivery. Check that both see the same target and only the responsible driver's account receives the citation.
- Play with dialogue muted. The intended vehicle, reason for the stop, compliance state, and all-clear must still be understandable.
