namespace FortniteReplayReader.Models;

/// <summary>One replicated GameState.TeamsLeft / PlayersLeft value and the world time it arrived.</summary>
public record TeamsLeftUpdate(double? WorldTime, int TeamsLeft, int? PlayersLeft);
