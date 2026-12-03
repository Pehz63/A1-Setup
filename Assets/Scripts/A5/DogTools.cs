using Meta.XR.MRUtilityKit;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>Assignment 5 room and voxel tools. Attach this to the Dog prefab instance.</summary>
public sealed class DogTools : MonoBehaviour
{
    private A5DogWorld dogWorld;

    private void Awake() => dogWorld = GetComponent<A5DogWorld>();

    public JArray GetTools()
    {
        var target = new JObject { ["type"] = "string", ["description"] = "A candidate ID from this turn." };
        var tools = new JArray
        {
            AIGatewayClient.FunctionTool("get_scene_candidates",
                "List all mapped objects in the current room with world positions, distances from the dog, and nearby relationships. " +
                "Directions use the headset or dog frame named in relativePositionMeters.reference. " +
                "Behind means farther along that frame's forward axis.", new JObject()),
            AIGatewayClient.FunctionTool("walk_to_target", "Walk to a spot beside a listed object.",
                new JObject { ["targetId"] = target }, "targetId")
        };

        // TODO 6.2. Register build_voxel_model with targetId and modelName.
        // TODO Bonus 2. Register build_custom_voxel_model with targetId and blocks.
        tools.Add(AIGatewayClient.FunctionTool("build_voxel_model",
            "Walk to a listed table then build a block model on it.",
            new JObject
            {
                ["targetId"] = target,
                ["modelName"] = new JObject { ["type"] = "string", ["description"] = "One of: tower, staircase, arch." }
            },
            "targetId", "modelName"));
        return tools;
    }

    public JObject ExecuteTool(string name, string argumentsJson)
    {
        JObject args;
        try
        {
            args = string.IsNullOrWhiteSpace(argumentsJson) ? new JObject() : JObject.Parse(argumentsJson);
        }
        catch (JsonException)
        {
            return ToolResult(false, "Tool arguments must be a JSON object.");
        }

        string targetId = StringArgument(args, "targetId");
        return name switch
        {
            "get_scene_candidates" => GetSceneCandidates(),
            "walk_to_target" => WalkToTarget(targetId),
            // TODO 6.3. Dispatch build_voxel_model to BuildVoxelModel().
            // TODO Bonus 3. Dispatch build_custom_voxel_model to BuildCustomVoxelModel().
            "build_voxel_model" => BuildVoxelModel(targetId, StringArgument(args, "modelName")),
            _ => ToolResult(false, "This tool is unavailable.")
        };
    }

    private JObject GetSceneCandidates()
    {
        // TODO 5.1. Replace this stub. Read the room with MRUK.Instance.GetCurrentRoom().
        // If MRUK or the room is unavailable, return an error with an empty candidates array.
        // Use dogWorld.BuildCandidateMetadata(room.Anchors) to fill result["candidates"].
        // The helper includes every mapped object type and skips room structure.
        // Return success for an available room, even when the array is empty.
        if (!dogWorld.TryGetCurrentRoom(out MRUKRoom room, out string error))
        {
            var failure = ToolResult(false, error);
            failure["candidates"] = new JArray();
            return failure;
        }

        var result = ToolResult(true, "Listed the mapped objects in the current room.");
        result["candidates"] = dogWorld.BuildCandidateMetadata(room.Anchors);
        return result;
    }

    private JObject WalkToTarget(string targetId)
    {
        // TODO 5.2. Replace this stub. Use dogWorld.TryResolveTarget() to get
        // the room and anchor for targetId, then pass them to dogWorld.TryStartWalk().
        // Return a ToolResult with targetId and say whether walking started.
        // If either helper fails, use its returned error as the message.
        if (!dogWorld.TryResolveTarget(targetId, out MRUKRoom room, out MRUKAnchor anchor, out string error))
            return ToolResult(false, error, targetId);

        if (!dogWorld.TryStartWalk(room, anchor, out error))
            return ToolResult(false, error, targetId);

        return ToolResult(true, "Walking started.", targetId);
    }

    private JObject BuildVoxelModel(string targetId, string modelName)
    {
        // TODO 6.1. Replace this stub. Use dogWorld.TryResolveTarget() to find
        // the table, dogWorld.TryGetPreset() to get the blocks for modelName,
        // and dogWorld.TryStartBuild() to walk there and build on arrival.
        // Return a ToolResult with targetId and say whether the build started.
        // If a helper fails, use its returned error as the message.
        if (!dogWorld.TryResolveTarget(targetId, out MRUKRoom room, out MRUKAnchor anchor, out string error))
            return ToolResult(false, error, targetId);

        if (!dogWorld.TryGetPreset(modelName, out var blocks, out error))
            return ToolResult(false, error, targetId);
        
        if (!dogWorld.TryStartBuild(room, anchor, modelName, blocks, out error))
            return ToolResult(false, error, targetId);
        
        return ToolResult(true, "Build started.", targetId);
    }

    private JObject BuildCustomVoxelModel(string targetId, JArray customBlocks)
    {
        // TODO Bonus 1. Follow the same pattern as BuildVoxelModel(), using
        // dogWorld.TryReadCustomBlocks() to validate the layout and get the blocks.
        // A layout needs 1–24 unique integer positions from 0 to 4 on each axis
        // and at least one block at y = 0. Pass "custom" as the model name
        // to dogWorld.TryStartBuild().
        return ToolResult(false, "Custom building is not implemented yet.", targetId);
    }

    private static JObject ToolResult(bool success, string message, string targetId = null)
    {
        var result = new JObject { ["status"] = success ? "ok" : "error", ["message"] = message };
        if (targetId != null) result["targetId"] = targetId;
        return result;
    }

    private static string StringArgument(JObject args, string key) =>
        args[key]?.Type == JTokenType.String ? (string)args[key] : string.Empty;
}
