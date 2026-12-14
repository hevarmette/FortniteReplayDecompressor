namespace FortniteReplayReader.Models;

public class GameData
{
    public string GameSessionId { get; set; }
    public DateTime? UtcTimeStartedMatch { get; set; }
    public float? MatchEndTime { get; set; }
    public string MapInfo { get; set; }
    public string CurrentPlaylist { get; set; }
    public IEnumerable<string> AdditionalPlaylistLevels { get; set; }
    public IList<string> ActiveGameplayModifiers { get; set; } = new List<string>();

    /// <summary>
    /// Actor Id of recording player.
    /// </summary>
    public uint? RecorderId { get; set; }

    public int? MaxPlayers { get; set; }
    public int? TotalTeams { get; set; }
    public int? TotalBots { get; set; }
    public int? TeamSize { get; set; }
    public int? TotalPlayerStructures { get; set; }

    public bool IsTournamentRound => TournamentRound > 0;
    public int? TournamentRound { get; set; }
    public bool? IsLargeTeamGame { get; set; }

    public float? AircraftStartTime { get; set; }
    public float? SafeZonesStartTime { get; set; }

    public uint? WinningTeam { get; set; }

    /// <summary>
    /// Every replicated value of GameState.TeamsLeft (and PlayersLeft) with the world time it arrived.
    /// TeamsLeft drops by one at the exact moment a team (a team of one in solos) is eliminated, so the
    /// drops give each team's elimination time and its placement (TeamsLeft after the drop + 1).
    /// </summary>
    public IList<TeamsLeftUpdate> TeamsLeftTimeline { get; } = new List<TeamsLeftUpdate>();
    public IEnumerable<int> WinningPlayerIds { get; set; }
}
