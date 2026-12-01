# Working with noise graphs

A noise graph (`.noisegraph`) is a node graph that bakes tileable 2D textures, flipbooks, variation atlases and 3D
volumes. People edit one in Unity's graph window. Agents and scripts work with one through the `noisegraph` commands
below, which run inside the open Unity Editor through the Unity Pipeline package (`com.unity.pipeline`).

## Rules

- **Edit graphs with the commands, not by rewriting the file.** The file is Graph Toolkit's internal format, and an
  open Editor keeps its own copy of a graph in memory: it won't see a change made to the file behind its back, and
  the next save from the Editor overwrites that change.
- **Look before you bake.** `render` writes a PNG you can open; `bake` overwrites textures that materials use and
  can't be undone. `bake` does nothing without `--confirm true`.
- **Nodes are referred to by index**, in the order `describe` lists them. Removing a node moves the ones after it
  down, so describe the graph again afterwards. A type name works in place of an index when the graph has only one
  node of that type (`--node Output`).
- **Set options before the settings that depend on them.** A Noise node only has `Jitter` while its `Type` is
  Worley. `set` and `add_node` apply options first when given both in one call.
- Editing commands save the graph file. Pass `--save false` to leave a change unsaved in the Editor.

## Commands

Run as `unity command noisegraph <name> ...` from the project folder. Add `--format json` for output to parse.
`unity command noisegraph` lists them with every parameter.

| Command | What it does |
|---|---|
| `node_types` | Every node type, with the options and inputs a new one starts with. |
| `list` | The noise graphs in the project. |
| `describe --graph <path>` | A graph's nodes, settings, wires, what each Output bakes, errors and warnings. |
| `validate --graph <path>` | Only the errors and warnings. |
| `render --graph <path> [--node N] [--port P] [--cell C] [--output-path F]` | Writes one cell of a node's image to a PNG and reports its darkest, brightest and average values. With no node, the first Output. Defaults to `Temp/NoiseGraph/<graph>.png`. |
| `create --graph <path> [--template <name>]` | A new graph: empty, or a copy of a template. |
| `templates` | The templates a new graph can start from. |
| `save_template --graph <path> [--name <name>]` | Copies a graph into `Assets/NoiseGraphTemplates` as a template. The original is left alone. |
| `set_template --graph <path> --template true\|false` | Makes a graph a template where it is, or stops it being one. |
| `add_node --graph <path> --type <name> [--values <json>]` | Adds a node and returns it with its index. |
| `set --graph <path> --node N --values <json>` | Sets options and settings by name. |
| `connect --graph <path> --from N --to M --to-port <name> [--from-port <name>]` | Wires an output into an input, replacing what was there. |
| `disconnect --graph <path> --node N --port <name>` | Removes the wire into an input. |
| `remove_node --graph <path> --node N` | Removes a node and its wires. |
| `randomize_seeds`, `auto_remap`, `fit_cube` | The whole-graph actions on the Output node. |
| `bake --graph <path> [--dry-run true] [--confirm true]` | Lists the files a bake would write; writes them with `--confirm true`. |
| `save --graph <path>` | Saves unsaved changes. |

## Values

`--values` is a JSON object of name to value, using the names `describe` shows (case and spaces don't matter):

```
unity command noisegraph set --graph Assets/Lava.noisegraph --node 0 --values '{"Type":"Worley","Frequency":6,"Invert":true}'
```

| Kind | Written as |
|---|---|
| number, whole number, true/false, text | `0.5`, `8`, `true`, `"Mask"` |
| a choice | its name: `"Worley"`, `"F2MinusF1"`, `"RGBA"`; sizes by their number: `256` |
| `[x, y]`, `[x, y, z]` | `[0.7, 0.5]` |
| a curve | keys as `[time, value]` (smoothed) or `[time, value, inTangent, outTangent]`: `[[0,0],[0.5,1],[1,0]]` |

Inputs of type `image` and `coordinates` take a wire, not a value: use `connect`. A number setting can take a wire
too, from a Curve Over Cycle, Cycle Time or Number Math node, which gives it a different value on each flipbook frame.

## A typical session

```
unity command noisegraph create --graph Assets/Textures/Cells.noisegraph
unity command noisegraph add_node --graph Assets/Textures/Cells.noisegraph --type Noise --values '{"Type":"Worley","Frequency":6}'
unity command noisegraph add_node --graph Assets/Textures/Cells.noisegraph --type Output --values '{"Size":256}'
unity command noisegraph connect --graph Assets/Textures/Cells.noisegraph --from 0 --to Output --to-port In
unity command noisegraph render --graph Assets/Textures/Cells.noisegraph
unity command noisegraph bake --graph Assets/Textures/Cells.noisegraph --confirm true
```

## How a graph is put together

- **Generators** make images: Noise, Shape, Shape 3D, Radial Falloff, Constant.
- **Coordinates** nodes (Warp, Polar Coordinates, Scroll) change where a generator samples from. Wire one into a
  generator's `Coordinates` input. This is how warping, radial streaks and scrolling are done.
- **Combine, Adjust and Maths** nodes take images in and send one out: Blend, Remap, Distance Field, Blur, Math,
  Invert, Clamp, Normal Map, Flow Map.
- **Animation** nodes (Curve Over Cycle, Cycle Time, Number Math) produce a number per flipbook frame, for wiring
  into number settings.
- **Output** bakes a texture. Its options choose 2D or 3D, a single texture, a flipbook or an atlas of variations,
  and the file format. A graph can have several Outputs, each with its own `Suffix`. **Preview** nodes only show
  an image in the preview panel.
- Graphs made before the editor moved into Unity Tools use the old `NoiseTextures` names and don't load until
  they're upgraded with **Tools > UnityTools > Upgrade Noise Graphs** (a warning lists them on every script reload).
- Images are tileable as long as every Noise node's `Frequency` is a whole number, which it always is.
- Values are 0 (black) to 1 (white). Blend clamps to that range; Math doesn't unless its `Clamp` is on.

## Variables and subgraphs

People add variables in the graph window's blackboard. The `noisegraph` commands can't create variables or add
subgraph nodes, but `describe` lists the ones a graph uses (`Variable (Local): Frequency`,
`Subgraph: <path of its graph>`).

- A **Local** variable is a named value that can be wired into several settings, so they change together.
  `randomize_seeds` skips a Seed with something wired in.
- **Input** and **Output** variables make a subgraph. They become the ports of its node in other graphs, and each use
  has its own inputs. A number input with nothing wired in uses the value on the subgraph node.
- A graph with an Output variable counts as a subgraph, so `validate` doesn't warn that it has no Output node.
- Subgraphs can be nested up to 16 deep, and one that contains itself is ignored, with a problem reported.
- For an example, describe the `Layered Noise` template. It shares one `Frequency` variable between two Noise nodes
  and uses `Templates/Subgraphs/Dimmer.noisegraph` twice with a different `Amount`. A copy of the template still uses
  the package's `Dimmer`, so don't edit that for one graph: copy it and use the copy.

## Templates

A template is any `.noisegraph` with the `NoiseGraphTemplate` asset label, wherever it is. The built-in ones are in
`Templates/` (`Packages/com.qhenshaw.unitytools/NoiseTextures/Templates`). People get a picker when they choose **Assets > Create > Noise Graph**: Blank or a template, each with
a preview. Picking one copies it, and the copy doesn't keep the label. People add their own by right-clicking a graph
and choosing **Noise Graph > Save As Template**. Templates are ordinary graphs, so `list` shows them too, with
`"template": true`. Don't bake a template; make a graph from it and bake that.

## Checking work

- `render` is the fast check. Its `min`, `max` and `average` tell you whether an image is black, clipped or flat
  without opening it; any node with an image output can be rendered, so a graph can be checked step by step.
- `validate` reports what the Output node would show: a texture too large for Unity, Outputs sharing a file, a
  volume that isn't a cube.
- The tests are in `Tests/Editor`. Run them with
  `unity command test run --filter UnityTools.NoiseTextures.Tests --filter-type Assembly`.

## Limits

- The commands need an open Editor with the Pipeline package installed. Without it the `UnityTools.NoiseTextures.Cli` assembly doesn't compile
  and the noise editor works as before, by hand.
- The commands can't show how a graph looks in the graph window, only what it produces.
- After changing C# in this folder, run `unity command script recompile` and wait for
  `unity command script recompile_status` to report `completed` before using the commands.
