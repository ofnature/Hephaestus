using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hephaestus.Features.Fleet;

/// <summary>
/// One item of a fleet request. In an ask and a take: how many the requester is short of. In an OFFER it also
/// says where the answering character has it (user, 2026-12-06: "the main thing is pinging for things the bots
/// might have in a retainer or saddlebag or on them, so that way don't have to gather it"). In a status: how
/// many are held for the requester.
/// </summary>
public sealed class FleetGatherItem
{
    [JsonPropertyName("itemId")]
    public uint ItemId { get; set; }

    [JsonPropertyName("count")]
    public int Count { get; set; }

    /// <summary>Offer: how many are in the bags right now.</summary>
    [JsonPropertyName("bags")]
    public int Bags { get; set; }

    /// <summary>Offer: how many the retainers hold, AS LAST SEEN - a store, not the game.</summary>
    [JsonPropertyName("retainers")]
    public int Retainers { get; set; }

    /// <summary>Offer: how many the saddlebag holds, if it was opened this session. For a person: nothing takes them out yet.</summary>
    [JsonPropertyName("saddlebag")]
    public int Saddlebag { get; set; }

    /// <summary>Offer: the character's gatherer can reach it.</summary>
    [JsonPropertyName("canGather")]
    public bool CanGather { get; set; }

    /// <summary>What the helper can bring without gathering: bags and retainers (the saddlebag is not fetched from).</summary>
    [JsonIgnore]
    public int Stock => Math.Max(0, Bags) + Math.Max(0, Retainers);
}

/// <summary>
/// A frame on the <c>hephaestus.gather</c> relay channel (user, 2026-12-06: "a gather from bots option,
/// using the lan hook to ping full access, not free trial toons, for components then have them gather it
/// and trade it to the requester").
///
/// The conversation: the requester ASKS the LAN for items; every idle paid character that has opted in
/// OFFERS the ones it HOLDS (bags, retainers, saddlebag) or its gatherer can reach; the requester TAKES one
/// helper for the lot it offered; the helper reports its STATUS while it fetches and when it holds the
/// goods; the requester may CANCEL.
///
/// EXTEND-ONLY, like every schema that crosses clients: a field may be added, never renamed or removed,
/// and a reader ignores what it does not know. Two clients on different builds must still understand
/// each other.
/// </summary>
public sealed class FleetGatherMessage
{
    [JsonPropertyName("act")]
    public string Act { get; set; } = string.Empty;

    /// <summary>The request this frame belongs to, so a late answer cannot land on a newer request.</summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>Who sent it: "Name@World".</summary>
    [JsonPropertyName("from")]
    public string From { get; set; } = string.Empty;

    /// <summary>Who it is for: "Name@World"; empty = everyone (an ask).</summary>
    [JsonPropertyName("to")]
    public string To { get; set; } = string.Empty;

    /// <summary>
    /// The sender can hand items over at all: a free trial account cannot trade or use a company chest,
    /// so it can neither help nor be helped. Travels with every frame rather than being looked up.
    /// </summary>
    [JsonPropertyName("canTrade")]
    public bool CanTrade { get; set; }

    /// <summary>A status frame's state: <see cref="FleetGather.Gathering"/>, <see cref="FleetGather.Holding"/> or <see cref="FleetGather.Failed"/>.</summary>
    [JsonPropertyName("state")]
    public string State { get; set; } = string.Empty;

    /// <summary>Words for a person: what the gatherer is doing, or why it gave up.</summary>
    [JsonPropertyName("text")]
    public string Text { get; set; } = string.Empty;

    /// <summary>Ask: what is wanted. Offer: what can be gathered. Take: what is assigned. Status: what was gathered.</summary>
    [JsonPropertyName("items")]
    public List<FleetGatherItem> Items { get; set; } = new();
}

/// <summary>The channel, the words of the protocol and its codec.</summary>
public static class FleetGather
{
    public const string Channel = "hephaestus.gather";

    public const string Ask = "ask";
    public const string Offer = "offer";
    public const string Take = "take";
    public const string StatusAct = "status";
    public const string Cancel = "cancel";

    public const string Gathering = "gathering";
    public const string Holding = "holding";
    public const string Failed = "failed";

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static string Serialize(FleetGatherMessage message) => JsonSerializer.Serialize(message, Json);

    /// <summary>Null for anything that is not a frame of ours: the relay carries other plugins' channels too, and a frame may come from a newer build.</summary>
    public static FleetGatherMessage? Parse(string json)
    {
        try
        {
            var message = JsonSerializer.Deserialize<FleetGatherMessage>(json, Json);
            if (message == null || message.Act.Length == 0 || message.Id.Length == 0 || message.From.Length == 0)
                return null;

            message.Items ??= new List<FleetGatherItem>();
            message.Items.RemoveAll(i => i == null || i.ItemId == 0 || i.Count <= 0);
            return message;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Two "Name@World" are the same character.</summary>
    public static bool Same(string a, string b) => a.Length > 0 && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
