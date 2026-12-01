using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json.Linq;
using Unity.GraphToolkit.Editor;
using Unity.Pipeline.Commands;
using UnityEditor;
using UnityEngine;
using UnityTools.NoiseTextures.Graphs;

namespace UnityTools.NoiseTextures.Cli
{
    /// <summary>
    /// Unity Pipeline commands for noise graphs, so a command line or an agent can read, build, edit, look at and
    /// bake them in the running Editor: <c>unity command noisegraph &lt;name&gt;</c>. Each is a thin wrapper over
    /// <see cref="NoiseGraphDescriber"/>, <see cref="NoiseGraphAuthoring"/> and <see cref="NoiseGraphBaker"/>.
    /// This assembly only compiles when com.unity.pipeline is installed.
    ///
    /// A graph is named by its asset path. A node is named by its index in the graph (as describe lists it), or by
    /// its type when the graph has only one of that type ("Output"). Editing commands save the graph unless told not to.
    /// </summary>
    static class NoiseGraphCommands
    {
        const string Group = "noisegraph";
        const string GraphArg = "Asset path of the graph, e.g. Assets/Textures/Lava.noisegraph.";
        const string NodeArg = "The node: its index as describe lists it, or its type name when the graph has only one of that type (e.g. Output).";
        const string SaveArg = "Save the graph file afterwards. Pass false to leave the change unsaved in the Editor.";

        static ExitCode Fail(CommandContext cmd, ExitCode code, string message)
        {
            cmd.Log.Error(message);
            return code;
        }

        // ---- Reading ----

        [CliGroupCommand(Group, "List every node type a noise graph can hold, with the options and inputs a new one starts with. Some inputs only appear for certain option values; describe the graph after setting an option to see them.",
            Effect = CommandEffect.ReadOnly)]
        internal static ExitCode NodeTypes(CommandContext cmd)
        {
            foreach (object type in NoiseGraphDescriber.NodeTypes()) cmd.Result.WriteRecord(type);
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "List the noise graphs in the project.", Effect = CommandEffect.ReadOnly)]
        internal static ExitCode List(CommandContext cmd)
        {
            string[] files = Directory.GetFiles("Assets", "*." + NoiseGraph.AssetExtension, SearchOption.AllDirectories);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
                cmd.Result.WriteRecord(new Dictionary<string, object> { ["path"] = Normalize(file), ["template"] = NoiseGraphTemplates.IsTemplate(Normalize(file)) });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Describe a noise graph: every node with its options, settings and wires, what each Output bakes, and any errors and warnings.",
            Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Describe(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out string path);
            if (code != ExitCode.Success) return code;
            cmd.Result.Write(NoiseGraphDescriber.Graph(loaded, path));
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "List what stops a noise graph baking (errors) and what will bake but probably isn't meant (warnings).",
            Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Validate(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out _);
            if (code != ExitCode.Success) return code;
            var errors = new List<string>();
            var warnings = new List<string>();
            loaded.Errors(errors);
            loaded.Warnings(warnings);
            foreach (string error in errors) cmd.Result.WriteRecord(new Dictionary<string, object> { ["kind"] = "error", ["message"] = error });
            foreach (string warning in warnings) cmd.Result.WriteRecord(new Dictionary<string, object> { ["kind"] = "warning", ["message"] = warning });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Write one cell of a node's image to an 8-bit PNG and report its size and its darkest, brightest and average values. " +
                                "With no node, the graph's first Output. Any node with an image output can be looked at, not only Outputs and Previews.",
            Effect = CommandEffect.Idempotent)]
        internal static ExitCode Render(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("node", NodeArg + " Omit for the first Output.")] string node = null,
            [CliArg("port", "Which of the node's image outputs, when it has several (e.g. a Normal Map's X). Omit for the first.")] string port = null,
            [CliArg("cell", "Which frame, variation or slice, from 0.")] int cell = 0,
            [CliArg("output-path", "Where to write the PNG, inside the project folder. Omit for Temp/NoiseGraph/<graph>.png, which Unity doesn't import.")] string outputPath = null)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out string path);
            if (code != ExitCode.Success) return code;
            INode target = null;
            if (!string.IsNullOrEmpty(node))
            {
                code = TryFindNode(cmd, loaded, node, out target, out _);
                if (code != ExitCode.Success) return code;
            }
            if (string.IsNullOrEmpty(outputPath)) outputPath = $"Temp/NoiseGraph/{Path.GetFileNameWithoutExtension(path)}.png";
            if (!InsideProject(outputPath)) return Fail(cmd, ExitCode.InvalidUsage, $"--output-path has to be inside the project folder; {outputPath} isn't.");

            NoiseGraphDescriber.RenderResult result;
            try
            {
                result = NoiseGraphDescriber.Render(loaded, target, port, cell, outputPath);
            }
            catch (InvalidOperationException exception)
            {
                return Fail(cmd, ExitCode.InvalidUsage, exception.Message);
            }
            if (result.Path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) AssetDatabase.ImportAsset(result.Path);
            cmd.Result.Write(new Dictionary<string, object>
            {
                ["path"] = result.Path,
                ["fullPath"] = Path.GetFullPath(result.Path).Replace('\\', '/'),
                ["shows"] = result.Shows,
                ["width"] = result.Width,
                ["height"] = result.Height,
                ["cell"] = result.Cell,
                ["cells"] = result.Cells,
                ["channels"] = result.Min.Length == 1 ? "grayscale" : "red, green, blue, alpha",
                ["min"] = result.Min,
                ["max"] = result.Max,
                ["average"] = result.Average,
                ["problems"] = result.Problems,
            });
            return ExitCode.Success;
        }

        // ---- Building and editing ----

        [CliGroupCommand(Group, "Create a new noise graph: empty, or a copy of a template. Add an Output node to an empty one to have something to bake.", Effect = CommandEffect.Additive)]
        internal static ExitCode Create(CommandContext cmd,
            [CliArg("graph", "Asset path for the new graph, under Assets/ and ending in .noisegraph.", Required = true)] string graph,
            [CliArg("template", "A template's name or path, as templates lists them. Omit for an empty graph.")] string template = null)
        {
            string templatePath = null;
            if (!string.IsNullOrWhiteSpace(template))
            {
                templatePath = NoiseGraphTemplates.Find(template);
                if (templatePath == null) return Fail(cmd, ExitCode.NotFound, $"There's no template called {template}. Use templates to see them.");
            }
            string path = Normalize(graph);
            if (!NoiseGraphBaker.IsGraphPath(path) || !path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase))
                return Fail(cmd, ExitCode.InvalidUsage, $"A noise graph's path is under Assets/ and ends in .{NoiseGraph.AssetExtension}; {graph} doesn't.");
            if (File.Exists(path)) return Fail(cmd, ExitCode.InvalidUsage, $"There's already a file at {path}.");
            string folder = Path.GetDirectoryName(path)?.Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(folder)) return Fail(cmd, ExitCode.NotFound, $"The folder {folder} doesn't exist.");
            NoiseGraph created = NoiseGraphTemplates.Create(path, templatePath);
            if (created == null) return Fail(cmd, ExitCode.Failed, $"Graph Toolkit couldn't create a graph at {path}.");
            GraphDatabase.SaveGraph(created);
            cmd.Result.Write(NoiseGraphDescriber.Graph(created, path));
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "List the templates a new noise graph can start from: any noise graph with the " + NoiseGraphTemplates.Label + " asset label.",
            Effect = CommandEffect.ReadOnly)]
        internal static ExitCode Templates(CommandContext cmd)
        {
            foreach (NoiseGraphTemplates.Template template in NoiseGraphTemplates.All())
                cmd.Result.WriteRecord(new Dictionary<string, object> { ["name"] = template.Name, ["path"] = template.Path, ["builtIn"] = template.IsBuiltIn });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Copy a noise graph into " + NoiseGraphTemplates.UserFolder + " as a template, so new graphs can start from it. The original isn't changed.",
            Effect = CommandEffect.Additive)]
        internal static ExitCode SaveTemplate(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("name", "The template's name. Omit to use the graph's.")] string name = null)
        {
            ExitCode code = TryLoad(cmd, graph, out _, out string path);
            if (code != ExitCode.Success) return code;
            string saved = NoiseGraphTemplates.SaveAsTemplate(path, name);
            if (saved == null) return Fail(cmd, ExitCode.Failed, $"Couldn't save {path} as a template.");
            cmd.Result.Write(new Dictionary<string, object> { ["name"] = System.IO.Path.GetFileNameWithoutExtension(saved), ["path"] = saved });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Make a noise graph a template where it is, or stop it being one, by adding or removing the " + NoiseGraphTemplates.Label + " asset label. The graph itself isn't changed.",
            Effect = CommandEffect.Idempotent)]
        internal static ExitCode SetTemplate(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("template", "true to make it a template, false to stop it being one.")] bool template = true)
        {
            ExitCode code = TryLoad(cmd, graph, out _, out string path);
            if (code != ExitCode.Success) return code;
            NoiseGraphTemplates.SetLabel(path, template);
            cmd.Result.Write(new Dictionary<string, object> { ["path"] = path, ["template"] = NoiseGraphTemplates.IsTemplate(path) });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Add a node to a noise graph and return it. Its index is how later commands refer to it.", Effect = CommandEffect.Additive)]
        internal static ExitCode AddNode(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("type", "The node type, as node_types names it, e.g. Noise, Blend, Radial Falloff.", Required = true)] string type,
            [CliArg("values", "Options and settings to set on the new node, as a JSON object of name to value, e.g. '{\"Type\":\"Worley\",\"Frequency\":8}'. See set.")] string values = null,
            [CliArg("x", "Where to put it in the graph window. Omit both x and y to place it to the right of the existing nodes.")] float? x = null,
            [CliArg("y", "Where to put it in the graph window.")] float? y = null,
            [CliArg("save", SaveArg)] bool save = true)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out _);
            if (code != ExitCode.Success) return code;
            Type nodeType = NoiseGraphNodeTypes.Find(type);
            if (nodeType == null)
            {
                var names = new List<string>();
                foreach (Type each in NoiseGraphNodeTypes.All) names.Add(NoiseGraphNodeTypes.TitleOf(each));
                return Fail(cmd, ExitCode.NotFound, $"There's no node type called \"{type}\". The types are: {string.Join(", ", names)}.");
            }
            code = TryParseValues(cmd, values, out Dictionary<string, object> parsed);
            if (code != ExitCode.Success) return code;

            Vector2 position = x.HasValue || y.HasValue ? new Vector2(x ?? 0f, y ?? 0f) : NextPosition(loaded);
            var problems = new List<string>();
            loaded.UndoBeginRecordGraph("Add Noise Graph Node");
            NoiseGraphNode added;
            try
            {
                added = (NoiseGraphNode)Activator.CreateInstance(nodeType);
                loaded.AddNode(added);
                added.Position = position;
                ApplyValues(added, parsed, problems);
            }
            finally
            {
                loaded.UndoEndRecordGraph();
            }
            if (save) GraphDatabase.SaveGraph(loaded);
            return WriteNode(cmd, loaded, added, problems);
        }

        [CliGroupCommand(Group, "Set options and settings on a node, by the names describe shows. Numbers, true/false and text are given as they are; " +
                                "a choice by its name; [x, y] and [x, y, z] as lists; a curve as a list of [time, value] keys. Options are applied first, since they decide which settings exist.",
            Effect = CommandEffect.Idempotent)]
        internal static ExitCode Set(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("node", NodeArg, Required = true)] string node,
            [CliArg("values", "A JSON object of name to value, e.g. '{\"Frequency\":8,\"Remap Min\":0.2,\"Invert\":true}'.", Required = true)] string values,
            [CliArg("save", SaveArg)] bool save = true)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out _);
            if (code != ExitCode.Success) return code;
            code = TryFindNode(cmd, loaded, node, out INode found, out _);
            if (code != ExitCode.Success) return code;
            if (found is not NoiseGraphNode target) return Fail(cmd, ExitCode.InvalidUsage, "Only noise nodes have settings to set; that node is a variable, constant or subgraph.");
            code = TryParseValues(cmd, values, out Dictionary<string, object> parsed);
            if (code != ExitCode.Success) return code;

            var problems = new List<string>();
            loaded.UndoBeginRecordGraph("Set Noise Graph Node Values");
            try
            {
                ApplyValues(target, parsed, problems);
            }
            finally
            {
                loaded.UndoEndRecordGraph();
            }
            if (save) GraphDatabase.SaveGraph(loaded);
            return WriteNode(cmd, loaded, target, problems);
        }

        [CliGroupCommand(Group, "Wire one node's output into another node's input, replacing whatever was wired into that input.", Effect = CommandEffect.Idempotent)]
        internal static ExitCode Connect(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("from", "The node the wire comes from. " + NodeArg, Required = true)] string from,
            [CliArg("to", "The node the wire goes into. " + NodeArg, Required = true)] string to,
            [CliArg("to-port", "The input on the 'to' node, e.g. In, Base, Layer, Coordinates, or a number setting such as Opacity.", Required = true)] string toPort,
            [CliArg("from-port", "The output on the 'from' node. Omit for its first output, which is the only one on most nodes.")] string fromPort = null,
            [CliArg("save", SaveArg)] bool save = true)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out _);
            if (code != ExitCode.Success) return code;
            code = TryFindNode(cmd, loaded, from, out INode source, out _);
            if (code != ExitCode.Success) return code;
            code = TryFindNode(cmd, loaded, to, out INode target, out _);
            if (code != ExitCode.Success) return code;

            IPort output = NoiseGraphDescriber.FindOutput(source, fromPort);
            if (output == null) return Fail(cmd, ExitCode.NotFound, $"The 'from' node has no output called \"{fromPort}\". It has: {PortNames(source.GetOutputPorts())}.");
            IPort input = NoiseGraphDescriber.FindInput(target, toPort);
            if (input == null) return Fail(cmd, ExitCode.NotFound, $"The 'to' node has no input called \"{toPort}\". It has: {PortNames(target.GetInputPorts())}.");
            if (output.DataType != input.DataType)
                return Fail(cmd, ExitCode.InvalidUsage, $"{output.Name} carries {Kind(output.DataType)} but {input.Name} takes {Kind(input.DataType)}.");

            bool connected;
            loaded.UndoBeginRecordGraph("Connect Noise Graph Nodes");
            try
            {
                if (input.IsConnected) loaded.Disconnect(input.FirstConnectedPort, input);
                connected = loaded.Connect(output, input);
            }
            finally
            {
                loaded.UndoEndRecordGraph();
            }
            if (!connected) return Fail(cmd, ExitCode.Failed, "Graph Toolkit refused the connection.");
            if (save) GraphDatabase.SaveGraph(loaded);
            return WriteNode(cmd, loaded, target, null);
        }

        [CliGroupCommand(Group, "Remove the wire going into one of a node's inputs.", Effect = CommandEffect.Idempotent)]
        internal static ExitCode Disconnect(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("node", "The node whose input is wired. " + NodeArg, Required = true)] string node,
            [CliArg("port", "The input to unwire.", Required = true)] string port,
            [CliArg("save", SaveArg)] bool save = true)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out _);
            if (code != ExitCode.Success) return code;
            code = TryFindNode(cmd, loaded, node, out INode target, out _);
            if (code != ExitCode.Success) return code;
            IPort input = NoiseGraphDescriber.FindInput(target, port);
            if (input == null) return Fail(cmd, ExitCode.NotFound, $"The node has no input called \"{port}\". It has: {PortNames(target.GetInputPorts())}.");
            if (input.IsConnected)
            {
                loaded.UndoBeginRecordGraph("Disconnect Noise Graph Nodes");
                try
                {
                    loaded.Disconnect(input.FirstConnectedPort, input);
                }
                finally
                {
                    loaded.UndoEndRecordGraph();
                }
                if (save) GraphDatabase.SaveGraph(loaded);
            }
            return WriteNode(cmd, loaded, target, null);
        }

        [CliGroupCommand(Group, "Remove a node and its wires. The nodes after it move down one index, so describe the graph again before referring to nodes by index.",
            Effect = CommandEffect.Destructive)]
        internal static ExitCode RemoveNode(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("node", NodeArg, Required = true)] string node,
            [CliArg("save", SaveArg)] bool save = true)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out string path);
            if (code != ExitCode.Success) return code;
            code = TryFindNode(cmd, loaded, node, out INode target, out _);
            if (code != ExitCode.Success) return code;
            loaded.UndoBeginRecordGraph("Remove Noise Graph Node");
            try
            {
                loaded.RemoveNode(target);
            }
            finally
            {
                loaded.UndoEndRecordGraph();
            }
            if (save) GraphDatabase.SaveGraph(loaded);
            cmd.Result.Write(NoiseGraphDescriber.Graph(loaded, path));
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Save a noise graph's unsaved changes to its file.", Effect = CommandEffect.Idempotent)]
        internal static ExitCode Save(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out string path);
            if (code != ExitCode.Success) return code;
            GraphDatabase.SaveGraph(loaded);
            cmd.Result.Write(new Dictionary<string, object> { ["path"] = path });
            return ExitCode.Success;
        }

        // ---- Whole-graph actions ----

        [CliGroupCommand(Group, "Give every node's Seed a new random value. Seeds wired to a constant or variable are left alone.", Effect = CommandEffect.Additive)]
        internal static ExitCode RandomizeSeeds(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("save", SaveArg)] bool save = true)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out _);
            if (code != ExitCode.Success) return code;
            int changed = NoiseGraphActions.RandomizeSeeds(loaded);
            if (save) GraphDatabase.SaveGraph(loaded);
            cmd.Result.Write(new Dictionary<string, object> { ["seedsChanged"] = changed });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Fit each Remap node wired straight into an Output to the darkest and brightest values of the whole bake, so the texture spans exactly black to white.",
            Effect = CommandEffect.Idempotent)]
        internal static ExitCode AutoRemap(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("save", SaveArg)] bool save = true)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out _);
            if (code != ExitCode.Success) return code;
            int fitted = NoiseGraphActions.AutoRemap(loaded);
            if (save) GraphDatabase.SaveGraph(loaded);
            cmd.Result.Write(new Dictionary<string, object> { ["remapsFitted"] = fitted });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Set every 3D Output's Columns and Rows so its volume is as deep as it is wide.", Effect = CommandEffect.Idempotent)]
        internal static ExitCode FitCube(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("save", SaveArg)] bool save = true)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out _);
            if (code != ExitCode.Success) return code;
            bool changed = NoiseGraphActions.FitCube(loaded);
            if (save) GraphDatabase.SaveGraph(loaded);
            cmd.Result.Write(new Dictionary<string, object> { ["changed"] = changed });
            return ExitCode.Success;
        }

        [CliGroupCommand(Group, "Bake every Output of a noise graph to a texture next to it, overwriting earlier bakes, with normal and flow maps where those are switched on. " +
                                "Without --confirm it only lists the files it would write. Not undoable via Ctrl+Z.",
            Effect = CommandEffect.Destructive)]
        internal static ExitCode Bake(CommandContext cmd,
            [CliArg("graph", GraphArg, Required = true)] string graph,
            [CliArg("confirm", "Write the files. Baking overwrites textures that materials may be using.")] bool confirm = false,
            [CliArg("dry-run", "List the files that would be written, and any errors, without writing anything.")] bool dryRun = false)
        {
            ExitCode code = TryLoad(cmd, graph, out NoiseGraph loaded, out string path);
            if (code != ExitCode.Success) return code;
            var errors = new List<string>();
            loaded.Errors(errors);
            List<OutputNode> outputs = loaded.Outputs();
            if (outputs.Count == 0) errors.Add("The graph has no Output node, so there's nothing to bake.");
            var files = new List<string>();
            foreach (OutputNode output in outputs) files.AddRange(NoiseGraphBaker.Files(path, output));

            if (errors.Count > 0)
            {
                foreach (string error in errors) cmd.Log.Error(error);
                return ExitCode.Failed;
            }
            bool write = confirm && !dryRun;
            if (write && NoiseGraphBaker.Bake(loaded, path) == null) return Fail(cmd, ExitCode.Failed, "The bake failed; see the Console.");
            if (!write && !dryRun) cmd.Log.Warning("Nothing was written. Pass --confirm to bake.");
            cmd.Result.Write(new Dictionary<string, object> { ["baked"] = write, ["files"] = files });
            return ExitCode.Success;
        }

        // ---- Helpers ----

        static string Normalize(string path) => (path ?? "").Trim().Replace('\\', '/');

        static ExitCode TryLoad(CommandContext cmd, string graph, out NoiseGraph loaded, out string path)
        {
            loaded = null;
            path = Normalize(graph);
            if (!NoiseGraphBaker.IsGraphPath(path)) return Fail(cmd, ExitCode.InvalidUsage, $"--graph is the asset path of a .{NoiseGraph.AssetExtension} file; \"{graph}\" isn't one.");
            if (!File.Exists(FileUtil.GetPhysicalPath(path))) return Fail(cmd, ExitCode.NotFound, $"There's no noise graph at {path}. Use list to see the project's graphs.");
            try
            {
                loaded = GraphDatabase.LoadGraph<NoiseGraph>(path);
            }
            catch (Exception exception)
            {
                return Fail(cmd, ExitCode.Failed, $"Couldn't load {path}: {exception.Message}");
            }
            return loaded != null ? ExitCode.Success : Fail(cmd, ExitCode.Failed, $"{path} isn't a noise graph.");
        }

        static ExitCode TryFindNode(CommandContext cmd, NoiseGraph graph, string node, out INode found, out int index)
        {
            found = null;
            var nodes = new List<INode>(graph.GetNodes());
            if (int.TryParse(node, out index))
            {
                if (index < 0 || index >= nodes.Count) return Fail(cmd, ExitCode.NotFound, $"The graph has nodes 0 to {nodes.Count - 1}; there's no node {index}.");
                found = nodes[index];
                return ExitCode.Success;
            }
            Type type = NoiseGraphNodeTypes.Find(node);
            index = -1;
            int matches = 0;
            for (int i = 0; type != null && i < nodes.Count; i++)
            {
                if (nodes[i].GetType() != type) continue;
                matches++;
                index = i;
            }
            if (matches == 1)
            {
                found = nodes[index];
                return ExitCode.Success;
            }
            return Fail(cmd, matches == 0 ? ExitCode.NotFound : ExitCode.InvalidUsage, matches == 0
                ? $"The graph has no \"{node}\" node. Use describe to see its nodes."
                : $"The graph has {matches} \"{node}\" nodes; refer to one by its index.");
        }

        static ExitCode TryParseValues(CommandContext cmd, string values, out Dictionary<string, object> parsed)
        {
            parsed = new Dictionary<string, object>();
            if (string.IsNullOrWhiteSpace(values)) return ExitCode.Success;
            try
            {
                foreach (KeyValuePair<string, JToken> pair in JObject.Parse(values)) parsed[pair.Key] = Plain(pair.Value);
                return ExitCode.Success;
            }
            catch (Exception exception)
            {
                return Fail(cmd, ExitCode.InvalidUsage, $"--values has to be a JSON object such as {{\"Frequency\":8}}: {exception.Message}");
            }
        }

        static object Plain(JToken token)
        {
            switch (token)
            {
                case JArray array:
                    var list = new List<object>();
                    foreach (JToken item in array) list.Add(Plain(item));
                    return list;
                case JValue value: return value.Value;
                default: return token.ToString();
            }
        }

        /// <summary>Options first, since they decide which settings exist; then everything else.</summary>
        static void ApplyValues(NoiseGraphNode node, Dictionary<string, object> values, List<string> problems)
        {
            foreach (KeyValuePair<string, object> pair in values)
                if (NoiseGraphDescriber.IsOption(node, pair.Key) && !NoiseGraphDescriber.Set(node, pair.Key, pair.Value, out string error)) problems.Add(error);
            foreach (KeyValuePair<string, object> pair in values)
                if (!NoiseGraphDescriber.IsOption(node, pair.Key) && !NoiseGraphDescriber.Set(node, pair.Key, pair.Value, out string error)) problems.Add(error);
        }

        /// <summary>Writes the node as it is now. Values that couldn't be set make the command fail, after the rest were applied.</summary>
        static ExitCode WriteNode(CommandContext cmd, NoiseGraph graph, INode node, List<string> problems)
        {
            var nodes = new List<INode>(graph.GetNodes());
            cmd.Result.Write(NoiseGraphDescriber.Node(nodes, nodes.IndexOf(node)));
            if (problems == null || problems.Count == 0) return ExitCode.Success;
            foreach (string problem in problems) cmd.Log.Error(problem);
            return ExitCode.InvalidUsage;
        }

        static Vector2 NextPosition(NoiseGraph graph)
        {
            float right = float.MinValue, top = 0f;
            foreach (INode node in graph.GetNodes())
            {
                if (node is not Node placed || placed.Position.x <= right) continue;
                right = placed.Position.x;
                top = placed.Position.y;
            }
            return right == float.MinValue ? Vector2.zero : new Vector2(right + 300f, top);
        }

        static string PortNames(IEnumerable<IPort> ports)
        {
            var names = new List<string>();
            foreach (IPort port in ports) names.Add(port.Name);
            return names.Count > 0 ? string.Join(", ", names) : "none";
        }

        static string Kind(Type type) => type == typeof(NoiseField) ? "an image" : type == typeof(NoiseCoordinates) ? "coordinates" : "a " + type.Name;

        static bool InsideProject(string path)
        {
            string project = Path.GetFullPath(".").TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return Path.GetFullPath(path).StartsWith(project, StringComparison.OrdinalIgnoreCase);
        }
    }
}
