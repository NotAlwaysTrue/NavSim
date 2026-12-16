# NavSim

NavSim is an offline 2v2 simulator for training and inspecting Barotrauma bot policies on two decks of the NavLab map. It runs [AdvancedAIFramework (AAF)](https://github.com/NotAlwaysTrue/AdvancedAIFramework) for team scheduling and [PathFindingOverhaul (PFO)](https://github.com/NotAlwaysTrue/PathFindingOverhaul) for pathfinding. A local C# process advances the simulation while Python runs the policy. Training requires no running game client or server.

[Simulator and map guide (Chinese)](docs/Simulator.md) · [Training and deployment guide (Chinese)](docs/Training.md) · [NavSimAI plugin source](NavSimAI/)

**Scope.** NavSim models movement, interactions, visibility, and scoring with simplified rules. The separate NavSimAI example uses a trained policy for in-game navigation and zone control. It issues no attack commands. The plugin ships as source with a checkpoint and has not been compiled or tested in game. All results below come from the offline simulator.

## Quick start

You need Windows, the .NET 8 SDK, Python with NumPy, a local Barotrauma installation, and the original `AAF-PFO-NavLab (2).zip` map archive. The map and game files are distributed separately. The reference run used Python 3.14.6 and NumPy 2.4.6 on CPU.

Run these commands in PowerShell from the repository root. Adjust the first three variables for your installation.

```powershell
$game = 'D:\SteamLibrary\steamapps\common\Barotrauma'
$map = Join-Path $HOME 'Downloads\AAF-PFO-NavLab (2).zip'
$py = 'python'

# Install NumPy if this interpreter does not have it.
& $py -m pip install numpy

# Build the simulator and run the C# checks.
.\Run.ps1 -GameDir $game -Map $map

# Train four policies, evaluate them on both sides, and record replays.
& $py train.py --game $game --map $map --backend aaf --seed 11 --batch 32 --updates 100

# Create the standalone report and distribution archive.
& $py publish.py

# Open the interactive simulator.
.\Start.ps1 -GameDir $game -Map $map -Python $py
```

The first build downloads pinned AAF and PFO source archives, checks their hashes, and restores NuGet packages. Later builds can reuse the cache. Pass the ZIP itself to the map loader. It expects the exact entry `AAF-PFO-NavLab/AAF-PFO-NavLab.sub` and uses specific entity IDs from that map. Another submarine requires a map adapter.

A fresh clone excludes the generated `results/` directory. Training creates the two checkpoints the live viewer loads, `mask.npz` and `kd_full.npz`, plus the other models, logs, and replay data. Publishing creates `results/NavSim.html` and `results/NavSim.zip`. If you already have the distribution archive, you can open its HTML report directly in a browser without installing dependencies.

## Explore the simulation

The viewer and detailed guides are currently in Chinese. The viewer offers two ways to inspect a match.

### Inspect partial visibility

Open `results/NavSim.html` and select the first replay. In the reference run at 5.50 seconds, B2 is climbing ladder 466. From A1's viewpoint, 22 of B2's 45 sample points are visible, but deck 332 still blocks the reference line. Reverse the viewing direction to compare the two perspectives.

A solid white line indicates a clear reference line. A dashed red line indicates an obstruction. Fine dotted lines show each pawn's remaining route, offset slightly for readability. The standalone report contains four recorded matches. Use the live viewer to change the outcome.

### Reroute a pawn

After training, run [Start.cmd](Start.cmd) with the default paths or use the explicit `Start.ps1` command above.

1. Enable navigation-only mode, assign A1 to the upper-right destination, and restart with those settings. Navigation-only mode keeps the timer and zone scoring active while disabling HP loss.
2. Pause at about 2.5 seconds, lock door 414, and resume. In the default scenario A1 detours via ladders 465 and 466.
3. Step through the route to inspect door states, pawn actions, and cumulative PFO query counts. A door command advances one physics tick. The simulator refuses to close an occupied passage.
4. Return A1 to policy control. The network takes over on A1's next decision.

The live viewer serves one active page on the loopback interface. The browser requests each tick at the selected playback speed, so a slow browser can slow playback. Close the page and press Ctrl+C in the console to stop the process before rebuilding.

## Repeat an experiment

The following commands reuse the variables from the quick start. The default output directory is `results/`. Use `--out` for a separate run to preserve existing weights and logs.

```powershell
# Rebuild and run the C# and Python checks with the default results.
.\Start.ps1 -Check -GameDir $game -Map $map -Python $py

# Re-evaluate saved policies and regenerate the replay data.
& $py train.py --game $game --map $map --eval-only
& $py checks.py --game $game --map $map

# Train a separate run and inspect it interactively.
& $py train.py --game $game --map $map --backend aaf --seed 23 --out results/run23
& $py live.py --game $game --map $map --out results/run23 --open

# Sample with the direct execution path.
& $py train.py --game $game --map $map --backend fast --out results/fast

# Publish from the top-level results directory.
& $py publish.py
```

The `aaf` backend uses AAF group scheduling. The `fast` backend applies team orders directly with the same one-tick delay, PFO queries, movement, and scoring. Evaluation checks both paths against each other.

## How it works

| Component | Responsibility |
| --- | --- |
| [World.cs](World.cs) | Creates one AAF group per team. Each simulated pawn implements `IAgent` and `ISimulationAgent`. Python supplies decisions and the group policy dispatches orders to members. |
| [Map.cs](Map.cs) | Reads eight rooms, six doors, four hatches, and four ladders from NavLab. Builds a `QMap` from connected strips and gives each match a separate `QuerySnapshot` for PFO's `QueryKernel.Run`. |
| [Physics.cs](Physics.cs) | Follows route nodes, waits for doors, handles ladders, checks rectangular bounds, and measures visibility. |
| [Program.cs](Program.cs) and [Live.cs](Live.cs) | Share the same clock and scoring rules across the binary batch protocol and the single-tick JSON interface. |
| [train.py](train.py) and [network.py](network.py) | Implement NumPy PPO, teacher–student distillation, side-swapped evaluation, and execution-path comparisons. |

### Timing and movement

Physics advances at 16 Hz. Every eight ticks, each team updates one active pawn while its teammate keeps the previous order. When both are active, they alternate. Manual overrides can update several pawns at once. AAF captures the plan on the first tick and publishes it on the next. The simulator waits for the scheduled work to finish to keep that delay fixed.

Pawns request a new route whenever their goal or a passage state changes. They check movement and passage bounds every tick. A door takes 0.3 seconds to open, rounded up to a physics tick. A pawn with no route waits for a passage change before trying again.

### Geometry and visibility

Coordinates use game display units with positive Y pointing up. A walking waypoint sits 110 units above the floor. Pawn rectangles are 40 units wide and 170, 100, or 146 units tall when standing, crouching, or climbing respectively.

The reference line joins a point at 76% of the source rectangle's height to one at 68% of the target's height. A separate 5 × 9 grid estimates the visible fraction of the target for observation and debugging. The simulation checks the reference line independently when resolving tags.

Fixed decks and closed passages block visibility. Four optional foreground panels let pawns walk behind them. Ladders are transparent by default. An optional mode treats each entire ladder rectangle as opaque. If several objects block a line, the viewer reports the first one in geometry-check order.

These dimensions are simulation assumptions. The model omits skeletal motion, ragdolls, swimming, currents, inertia, pawn-to-pawn collisions, and item physics. Its movement and visibility have not been calibrated frame by frame against the game.

### Match rules and rewards

A match lasts up to 24 seconds. Each pawn starts with 10 HP and can tag one opponent every 0.5 seconds. Both teams resolve tags simultaneously. A pawn cannot tag while climbing or waiting for a door. A valid tag requires a clear reference line and a waypoint distance of at most 960 units. It costs the opponent 1 HP. If the preferred opponent is unavailable, the simulator checks the other one.

Exclusive control of the active zone earns one point per decision step. The zone switches decks once per match. A team loses when both pawns leave play. Simultaneous elimination is a draw. At timeout, the higher zone score wins, with equal scores yielding a draw.

Rewards are zero-sum. Each point of net HP change is worth 0.025, each elimination 0.18, each uncontested zone step 0.04, and a win or loss ±1.

## Reference results

The network takes 64 inputs, uses two 48-unit tanh layers, and outputs 24 action logits plus one value estimate. Each action combines six destinations, two postures, and two opponent preferences. The last nine inputs encode the other three pawns' navigation goals and validity flags. The masked policy and both students receive zeros in those fields. **Every policy still sees all pawn positions, pawn states, and passage states.**

Each of the four models trained for 100 updates of 32 matches, alternating sides. Students collected their own trajectories and used teacher distributions at temperature 1.5. The run covered **12,800 matches**, 453,411 valid decision steps, 906,822 committed team plans, and 498,474 PFO queries. The four training loops took about 32 seconds on the reference machine, excluding compilation, evaluation, and replay export.

| Policy | Wins / draws / losses | Mean score |
| --- | ---: | ---: |
| Untrained | 48 / 12 / 196 | 21.09% |
| Other pawns' goals masked throughout | 207 / 11 / 38 | 83.01% |
| Other pawns' goals visible throughout | 206 / 9 / 41 | 82.23% |
| Privileged model with goals masked only at evaluation | 201 / 12 / 43 | 80.86% |
| Student of the privileged teacher | 205 / 10 / 41 | 82.03% |
| Student of the masked teacher | 200 / 14 / 42 | 80.86% |

Each row covers 256 matches across four scenarios, with 32 fixed starts per scenario and both sides played. A win scores 1, a draw 0.5, and a loss 0. The opponents were two scripted variants held out from training. Replay 4 separately shows two networks playing each other.

This run used a single training seed, 11. The scenarios used different starts, so differences between scenarios cannot isolate the effect of one obstruction. The masked policy is a useful integration baseline. The experiment does not establish a consistent benefit from privileged goals or distillation.

### Execution consistency

Across 16 random-action matches, both backends produced identical observations, tags, rewards, and outcomes for 561 paired decision steps. A further 1,536 evaluation matches in 48 batches produced matching SHA-256 hashes of the observations, rewards, terminal flags, and outcomes. These checks establish agreement between the two offline execution paths. In-game behavior remains unverified.

## In-game example

[NavSimAI](NavSimAI/) includes a [masked checkpoint](NavSimAI/Model/mask.npz) so the plugin can be built independently of the training output. It runs inference in C# and sends navigation goals to AAF's `CharacterAgent`. The example targets four bots in the supported NavLab area and uses the navigation service registered with AAF.

See the [build, installation, and console instructions (Chinese)](docs/Training.md#%E9%83%A8%E7%BD%B2%E5%88%B0%E6%B8%B8%E6%88%8F%E5%86%85%E7%9A%84-aaf-%E6%A0%B7%E4%BE%8B). The plugin is a separate project. Building the offline simulator does not compile it.

## Pinned dependencies

[Run.ps1](Run.ps1) downloads and verifies [AAF 3aac587](https://github.com/NotAlwaysTrue/AdvancedAIFramework/tree/3aac587f2f4615029debf31ca79742e6a89c6c08) and [PFO 269535a](https://github.com/NotAlwaysTrue/PathFindingOverhaul/tree/269535a28eadea5f49fe94dee3a3e280650cc16a). The project uses Barotrauma reference assemblies 1.15.38.1. NavSim calls PFO's internal query kernel directly, so rerun the build and consistency checks after changing upstream revisions.

The reference NavLab ZIP has SHA-256 digest `4D5CF22454DF422CD678FCAB4CFCA14B8F2EBC09E73262DE8708A9E8BBBC0859`.
