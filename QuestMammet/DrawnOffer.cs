namespace QuestMammet;

/// <summary>An offer icon the game has for the current map (Map.UnacceptedQuestMarkers).</summary>
public sealed record DrawnOffer(uint QuestRow, uint TerritoryId, uint MapId, uint LevelId, uint IconId, string Label);
