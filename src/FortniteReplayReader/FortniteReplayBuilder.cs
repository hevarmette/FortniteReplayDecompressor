using System.Diagnostics.CodeAnalysis;
using FortniteReplayReader.Models;
using FortniteReplayReader.Models.NetFieldExports;
using FortniteReplayReader.Models.NetFieldExports.Weapons;

namespace FortniteReplayReader;


/// <summary>
/// Responsible for constructing the <see cref="FortniteReplay"/> out of the received exports.
/// </summary>
public class FortniteReplayBuilder
{
    private readonly GameData GameData = new();
    private readonly MapData MapData = new();
    private readonly List<KillFeedEntry> KillFeed = new();

    private readonly Dictionary<uint, uint> _actorToChannel = new();
    private readonly Dictionary<uint, uint> _channelToActor = new();
    private readonly Dictionary<uint, uint> _pawnChannelToStateChannel = new();

    /// <summary>
    /// Sometimes we receive a PlayerPawn but we havent received the PlayerState yet, so we dont want to processes these yet.
    /// </summary>
    private readonly Dictionary<uint, List<QueuedPlayerPawn>> _queuedPlayerPawns = new();

    private readonly HashSet<uint> _onlySpectatingPlayers = new();
    private readonly Dictionary<uint, PlayerData> _players = new();
    private readonly Dictionary<int?, TeamData> _teams = new();
    private readonly Dictionary<uint, Llama> _llamas = new();
    private readonly Dictionary<int, RebootVan> _rebootVans = new();
    private readonly Dictionary<uint, Models.SupplyDrop> _drops = new();

    private readonly Dictionary<uint, Inventory> _inventories = new();
    private readonly Dictionary<uint, WeaponData> _weapons = new();
    private readonly Dictionary<uint, WeaponData> _unknownWeapons = new();

    private float? ReplicatedWorldTimeSeconds = 0;
    private double? ReplicatedWorldTimeSecondsDouble = 0;

    /// <summary>
    /// In-progress edits keyed by build-piece channel: the player currently editing it and when they
    /// started. An edit is "completed" when EditingPlayer transitions back to none on that channel.
    /// (Debug mode only; see Task 6 / docs/findings/06-edits.md.)
    /// </summary>
    private readonly Dictionary<uint, (PlayerData player, double? startTime)> _activeEdits = new();

    public void AddActorChannel(uint channelIndex, uint guid)
    {
        if (_channelToActor.TryGetValue(channelIndex, out var oldGuid) && oldGuid != guid)
        {
            _actorToChannel.Remove(oldGuid);
            _pawnChannelToStateChannel.Remove(channelIndex);
        }
        _actorToChannel[guid] = channelIndex;
        _channelToActor[channelIndex] = guid;
    }

    public void RemoveChannel(uint channelIndex)
    {
        _weapons.Remove(channelIndex);
        _unknownWeapons.Remove(channelIndex);
        _pawnChannelToStateChannel.Remove(channelIndex);
        if (_channelToActor.Remove(channelIndex, out var oldGuid))
        {
            _actorToChannel.Remove(oldGuid);
        }
    }

    /// <summary>
    /// Once a replay is fully parsed, add the data build over time to the replay.
    /// </summary>
    /// <param name="replay"></param>
    /// <returns>FortniteReplay</returns>
    public FortniteReplay Build(FortniteReplay replay)
    {
        UpdateTeamData();
        replay.GameData = GameData;
        replay.MapData = MapData;
        replay.KillFeed = KillFeed;
        replay.TeamData = _teams.Values;
        replay.PlayerData = _players.Values;
        return replay;
    }

    private bool TryGetPlayerDataFromActor(uint guid, [NotNullWhen(returnValue: true)] out PlayerData? playerData)
    {
        if (_actorToChannel.TryGetValue(guid, out var pawnChannel))
        {
            if (_pawnChannelToStateChannel.TryGetValue(pawnChannel, out var stateChannel))
            {
                return _players.TryGetValue(stateChannel, out playerData);
            }
        }
        playerData = null;
        return false;
    }

    private bool TryGetPlayerDataFromPawn(uint pawn, [NotNullWhen(returnValue: true)] out PlayerData? playerData)
    {
        if (_pawnChannelToStateChannel.TryGetValue(pawn, out var stateChannel))
        {
            return _players.TryGetValue(stateChannel, out playerData);
        }
        playerData = null;
        return false;
    }

    private void HandleQueuedPlayerPawns(uint stateChannelIndex)
    {
        if (_channelToActor.TryGetValue(stateChannelIndex, out var actorId))
        {
            if (_queuedPlayerPawns.Remove(actorId, out var playerPawns))
            {
                foreach (var playerPawn in playerPawns)
                {
                    UpdatePlayerPawn(playerPawn.ChannelId, playerPawn.PlayerPawn);
                }
            }
        }
    }

    public void UpdateGameState(GameState state)
    {
        GameData.GameSessionId ??= state?.GameSessionId;
        GameData.UtcTimeStartedMatch ??= state.UtcTimeStartedMatch?.Time;
        GameData.MatchEndTime ??= state.EndGameStartTime;
        GameData.MapInfo ??= state.MapInfo?.Name;

        GameData.IsLargeTeamGame ??= state.bIsLargeTeamGame;
        GameData.TournamentRound ??= state.EventTournamentRound;

        GameData.AdditionalPlaylistLevels ??= state.AdditionalPlaylistLevelsStreamed?.Select(i => i.Name);

        GameData.MaxPlayers ??= state.TeamCount;
        GameData.TeamSize ??= state.TeamSize;
        GameData.TeamSize ??= state.ActiveTeamNums?.Length;
        GameData.TotalBots = state.PlayerBotsLeft > GameData.TotalBots ? state.PlayerBotsLeft : GameData.TotalBots;

        GameData.TotalPlayerStructures ??= state.TotalPlayerStructures;

        if (state.TeamsLeft.HasValue &&
            (GameData.TeamsLeftTimeline.Count == 0 || GameData.TeamsLeftTimeline[^1].TeamsLeft != state.TeamsLeft.Value || GameData.TeamsLeftTimeline[^1].PlayersLeft != state.PlayersLeft))
        {
            GameData.TeamsLeftTimeline.Add(new TeamsLeftUpdate(
                state.ReplicatedWorldTimeSecondsDouble ?? state.ReplicatedWorldTimeSeconds ?? ReplicatedWorldTimeSecondsDouble,
                state.TeamsLeft.Value, state.PlayersLeft));
        }

        GameData.AircraftStartTime ??= state.AircraftStartTime;
        GameData.SafeZonesStartTime ??= state.SafeZonesStartTime;

        MapData.BattleBusFlightPaths ??= state.TeamFlightPaths?.Select(i => new BattleBus(i) { Skin = state.DefaultBattleBus?.Name });

        if (state.ReplicatedWorldTimeSeconds != null)
        {
            ReplicatedWorldTimeSeconds = state.ReplicatedWorldTimeSeconds;
        }

        if (state.ReplicatedWorldTimeSecondsDouble != null)
        {
            ReplicatedWorldTimeSecondsDouble = state.ReplicatedWorldTimeSecondsDouble;
        }


        GameData.WinningPlayerIds ??= state.WinningPlayerList;
        GameData.WinningTeam ??= state.WinningTeam;
        if (GameData.RecorderId is null && state.RecorderPlayerState?.Value is { } recorderId)
        {
            GameData.RecorderId = recorderId;

            // The recorder's player state can be read before the game state names it.
            foreach (KeyValuePair<uint, PlayerData> player in _players)
            {
                if (_channelToActor.TryGetValue(player.Key, out uint actorId) && actorId == recorderId)
                {
                    player.Value.IsReplayOwner = true;
                }
            }
        }
    }

    public void UpdatePrivateName(uint channelIndex, PlayerNameData playerNameData)
    {
        if (_players.TryGetValue(channelIndex, out var playerData))
        {
            playerData.PlayerName = playerNameData.DecodedName;
        }
    }

    public void UpdatePlaylistInfo(PlaylistInfo playlist) => GameData.CurrentPlaylist ??= playlist.Name;

    public void UpdateGameplayModifiers(ActiveGameplayModifier modifier) => GameData.ActiveGameplayModifiers.Add(modifier.ModifierDef?.Name);

    public void UpdateTeamData()
    {
        foreach (var playerData in _players.Values)
        {
            if (playerData?.TeamIndex == null)
            {
                continue;
            }

            if (!_teams.TryGetValue(playerData.TeamIndex, out var teamData))
            {
                _teams[playerData.TeamIndex] = new TeamData()
                {
                    TeamIndex = playerData.TeamIndex,
                    PlayerIds = new List<int?>() { playerData.Id },
                    PlayerNames = new List<string?>() { playerData.PlayerName ?? playerData.PlayerId },
                    Placement = playerData.Placement,
                    PartyOwnerId = playerData.IsPartyLeader ? playerData.Id : null,
                    TeamKills = playerData.TeamKills
                };
                continue;
            }

            teamData.Placement ??= playerData.Placement;
            teamData.TeamKills ??= playerData.TeamKills;

            teamData.PlayerIds.Add(playerData.Id);
            teamData.PlayerNames.Add(playerData.PlayerName ?? playerData.PlayerId);
            if (playerData.IsPartyLeader)
            {
                teamData.PartyOwnerId = playerData.Id;
            }
        }
    }

    public void UpdatePlayerState(uint channelIndex, FortPlayerState state)
    {
        if (state.bOnlySpectator == true)
        {
            _onlySpectatingPlayers.Add(channelIndex);
            return;
        }

        if (_onlySpectatingPlayers.Contains(channelIndex))
        {
            return;
        }

        var isNewPlayer = !_players.TryGetValue(channelIndex, out var playerData);

        if (isNewPlayer)
        {
            playerData = new PlayerData(state);

            if (_channelToActor.TryGetValue(channelIndex, out var actorId) && actorId == GameData.RecorderId)
            {
                playerData.IsReplayOwner = true;
            }

            _players[channelIndex] = playerData;
        }

        if (state.RebootCounter > 0 && state.RebootCounter > playerData.RebootCounter)
        {
            playerData.RebootCounter = state.RebootCounter;
        }

        if (state.RebootCounter > 0 || state.bDBNO != null || state.DeathCause != null || state.DeathLocation != null)
        {
            UpdateKillFeed(channelIndex, playerData, state);
        }

        if (state.TeamIndex > 0)
        {
            playerData.TeamIndex = state.TeamIndex;
        }

        if (state.Place != null && playerData.PlaceTime == null)
        {
            playerData.PlaceTime = ReplicatedWorldTimeSecondsDouble ?? ReplicatedWorldTimeSeconds;
        }

        if (state.bIsDisconnected == true && playerData.DisconnectTime == null)
        {
            playerData.DisconnectTime = ReplicatedWorldTimeSecondsDouble ?? ReplicatedWorldTimeSeconds;
        }

        playerData.Placement ??= state.Place;
        playerData.TeamKills = state.TeamKillScore ?? playerData.TeamKills;
        playerData.TeamScorePlacement = state.TeamScorePlacement ?? playerData.TeamScorePlacement;
        if (state.SquadId > 0)
        {
            playerData.SquadId = state.SquadId;
        }
        playerData.Kills = state.KillScore ?? playerData.Kills;
        playerData.HasThankedBusDriver ??= state.bThankedBusDriver;
        playerData.Disconnected ??= state.bIsDisconnected;

        playerData.DeathCause ??= state.DeathCause;
        playerData.DeathLocation ??= state.DeathLocation;
        playerData.DeathCircumstance ??= state.DeathCircumstance;
        playerData.DeathTags ??= state.DeathTags?.Tags?.Select(i => i.TagName);

        if (state.DeathTags != null)
        {
            playerData.DeathTime = ReplicatedWorldTimeSeconds;
            playerData.DeathTimeDouble = ReplicatedWorldTimeSecondsDouble;
        }

        playerData.Cosmetics.Parts ??= state.Parts?.Name;
        playerData.Cosmetics.VariantRequiredCharacterParts ??= state.VariantRequiredCharacterParts?.Select(i => i.Name);


        if (isNewPlayer)
        {
            HandleQueuedPlayerPawns(channelIndex);
        }
    }

    public void UpdateKillFeed(uint channelIndex, PlayerData data, FortPlayerState state)
    {
        var entry = new KillFeedEntry()
        {
            ReplicatedWorldTimeSeconds = ReplicatedWorldTimeSeconds,
            ReplicatedWorldTimeSecondsDouble = ReplicatedWorldTimeSecondsDouble,
        };

        if (state.RebootCounter != null)
        {
            entry.IsRevived = true;
        }

        if (state.bDBNO == true)
        {
            entry.IsDowned = true;
        }

        if (_actorToChannel.TryGetValue(state.FinisherOrDowner.GetValueOrDefault(), out var actorChannelIndex))
        {
            if (_players.TryGetValue(actorChannelIndex, out var finisherOrDownerData))
            {
                entry.FinisherOrDowner = finisherOrDownerData.Id;
                entry.FinisherOrDownerName = finisherOrDownerData.PlayerId;
                entry.FinisherOrDownerIsBot = finisherOrDownerData.IsBot;
            }
        }

        entry.PlayerId = data.Id;
        entry.PlayerName = data.PlayerId;
        entry.PlayerIsBot = data.IsBot;

        entry.Distance ??= state.Distance;
        entry.DeathCause ??= state.DeathCause;
        entry.DeathLocation ??= state.DeathLocation;
        entry.DeathCircumstance ??= state.DeathCircumstance;
        entry.DeathTags ??= state.DeathTags?.Tags?.Select(i => i.TagName);

        KillFeed.Add(entry);
    }

    /// <summary>
    /// Consume a BatchedDamageCues RPC. The cue is multicast from the ATTACKER's pawn channel and only
    /// carries the victim (<see cref="BatchedDamageCues.HitActor"/>), magnitude and hit flags — there is
    /// no attacker field. So the attacker is inferred from <paramref name="channelIndex"/> (the owning
    /// pawn channel).
    ///
    /// About HitActor (established empirically, see docs/findings/05-damage.md): most cues' HitActor is
    /// the MAP ENVIRONMENT (terrain/cliffs/walls/water) — i.e. shots that hit the world, not a player.
    /// In these Reload tournaments every combatant is a real player (no AI). We only accumulate
    /// player-vs-player damage when the victim resolves to a lobby player; everything else is counted on
    /// the attacker as environment/suppressive fire so the PvP totals stay clean. Returns true iff the
    /// victim resolved to a lobby player.
    /// </summary>
    public bool UpdateDamageCues(uint channelIndex, Models.NetFieldExports.RPC.BatchedDamageCues cues)
    {
        if (cues.bIsValid == false)
        {
            return false;
        }
        if (cues.Magnitude is not float magnitude || cues.HitActor is not uint victimActor)
        {
            return false;
        }

        var attackerResolved = TryGetPlayerDataFromPawn(channelIndex, out var attacker);
        var victimResolved = TryGetPlayerDataFromActor(victimActor, out var victim);

        // Victim is not a lobby player: the shot hit the map environment. Record as environment fire.
        if (!victimResolved)
        {
            if (attackerResolved && attacker is not null)
            {
                attacker.DamageToEnvironment += magnitude;
                attacker.DamageToEnvironmentEventCount++;
            }
            return false;
        }

        // Victim is a lobby player: this is a player-vs-player hit.
        var ev = new DamageEvent
        {
            Magnitude = magnitude,
            IsFatal = cues.bIsFatal == true,
            IsCritical = cues.bIsCritical == true,
            IsShield = cues.bIsShield == true,
            AttackerResolved = attackerResolved,
            VictimResolved = victimResolved,
            VictimEpicId = victim?.PlayerId,
            Time = ReplicatedWorldTimeSeconds,
            TimeDouble = ReplicatedWorldTimeSecondsDouble,
            Location = cues.Location,
        };

        if (attackerResolved && attacker is not null)
        {
            attacker.DamageDealt += magnitude;
            attacker.DamageDealtEventCount++;
            attacker.DamageEvents.Add(ev);
        }

        if (victimResolved && victim is not null)
        {
            victim.DamageTaken += magnitude;
            victim.DamageTakenEventCount++;
        }

        return true;
    }

    /// <summary>
    /// Track editing on a build piece (Debug mode). <see cref="BaseBuild.EditingPlayer"/> is the actor
    /// GUID of the pawn currently editing the piece; it transitions to a player when an edit starts and
    /// back to 0/none when it ends. We pair those transitions per build-piece channel to count edits and
    /// (tentatively) time them. See docs/findings/06-edits.md for reliability caveats.
    /// </summary>
    public void UpdateBuild(uint channelIndex, Models.NetFieldExports.Vehicles.BaseBuild build)
    {
        // EditingPlayer may be null on an update that doesn't touch it; ignore those (no transition info).
        if (build.EditingPlayer is null)
        {
            return;
        }

        var editingGuid = build.EditingPlayer.Value; // 0 (or invalid) == nobody editing
        var hadActive = _activeEdits.TryGetValue(channelIndex, out var active);

        if (editingGuid > 0)
        {
            // An edit is (or just became) active on this piece.
            if (!hadActive)
            {
                // EditingPlayer may be a pawn actor GUID OR a player-state actor GUID. Try the pawn
                // chain first, then resolve it directly as a player-state channel.
                if (!TryGetPlayerDataFromActor(editingGuid, out var editor)
                    && _actorToChannel.TryGetValue(editingGuid, out var directChannel))
                {
                    _players.TryGetValue(directChannel, out editor);
                }
                _activeEdits[channelIndex] = (editor!, ReplicatedWorldTimeSecondsDouble);
            }
            return;
        }

        // editingGuid == 0: editing ended on this piece. Close any active edit.
        if (hadActive)
        {
            _activeEdits.Remove(channelIndex);
            if (active.player is not null)
            {
                var ev = new EditEvent
                {
                    BuildChannel = channelIndex,
                    StartTime = active.startTime,
                    EndTime = ReplicatedWorldTimeSecondsDouble,
                };
                active.player.EditCount++;
                active.player.EditEvents.Add(ev);
                // Only fold plausible durations into the aggregate. A real competitive edit is well
                // under a second to a few seconds; long values are pieces left flagged / not a single
                // continuous edit (observed up to several minutes). Count the edit, cap the duration.
                if (ev.DurationSeconds is double d && d >= 0 && d <= EditDurationCapSeconds)
                {
                    active.player.EditTotalDurationSeconds += d;
                    active.player.EditTimedCount++;
                }
            }
        }
    }

    /// <summary>Max plausible single-edit duration (seconds) folded into duration aggregates. See UpdateBuild.</summary>
    public const double EditDurationCapSeconds = 10.0;

    /// <summary>
    /// Record a ClientObservedStats name/value pair (Debug mode) against the owning pawn's player.
    /// </summary>
    public void UpdateClientObservedStats(uint channelIndex, FortClientObservedStat stat)
    {
        if (string.IsNullOrEmpty(stat.StatName) || stat.StatValue is not int value)
        {
            return;
        }
        if (TryGetPlayerDataFromPawn(channelIndex, out var player))
        {
            player.ObservedStats[stat.StatName] = value;
        }
    }

    public void UpdatePlayerPawn(uint channelIndex, PlayerPawn pawn)
    {
        PlayerData playerState;

        if (pawn.PlayerState.HasValue)
        {
            // Update _pawnChannelToStateChannel everytime we receive a PlayerState value for a given channel
            var actorId = pawn.PlayerState.Value;
            if (_actorToChannel.TryGetValue(actorId, out var stateChannelIndex))
            {
                foreach (var kv in _pawnChannelToStateChannel.Where(kv => kv.Value == stateChannelIndex && kv.Key != channelIndex).ToList())
                {
                    _pawnChannelToStateChannel.Remove(kv.Key);
                }
                _pawnChannelToStateChannel[channelIndex] = stateChannelIndex;
            }
            else
            {
                if (!_queuedPlayerPawns.TryGetValue(actorId, out var playerPawns))
                {
                    playerPawns = new List<QueuedPlayerPawn>();
                    _queuedPlayerPawns[actorId] = playerPawns;
                }

                playerPawns.Add(new QueuedPlayerPawn
                {
                    ChannelId = channelIndex,
                    PlayerPawn = pawn
                });

                return;
            }

            playerState = _players[stateChannelIndex];

        }
        else
        {
            if (!TryGetPlayerDataFromPawn(channelIndex, out playerState))
            {
                return;
            }
        }

        playerState.Cosmetics.Character ??= pawn.Character?.Name;
        playerState.Cosmetics.BannerColorId ??= pawn.BannerColorId;
        playerState.Cosmetics.BannerIconId ??= pawn.BannerIconId;
        playerState.Cosmetics.IsDefaultCharacter ??= pawn.bIsDefaultCharacter;
        playerState.Cosmetics.Backpack ??= pawn.Backpack?.Name;
        playerState.Cosmetics.PetSkin ??= pawn.PetSkin?.Name;
        playerState.Cosmetics.Glider ??= pawn.Glider?.Name;
        playerState.Cosmetics.LoadingScreen ??= pawn.LoadingScreen?.Name;
        playerState.Cosmetics.MusicPack ??= pawn.MusicPack?.Name;
        playerState.Cosmetics.Pickaxe ??= pawn.Pickaxe?.Name;
        playerState.Cosmetics.SkyDiveContrail ??= pawn.SkyDiveContrail?.Name;
        playerState.Cosmetics.Dances ??= pawn.Dances?.Select(i => i.Name);
        playerState.Cosmetics.ItemWraps ??= pawn.ItemWraps?.Select(i => i.Name);

        if (pawn.CurrentWeapon != null)
        {
            playerState.CurrentWeapon = pawn.CurrentWeapon;
        }

        var hasFlags =
            pawn.bIsCrouched.HasValue ||
            pawn.bIsInAnyStorm.HasValue ||
            pawn.bIsZiplining.HasValue ||
            pawn.bIsTargeting.HasValue ||
            pawn.bIsHonking.HasValue ||
            pawn.bIsJumping.HasValue ||
            pawn.bIsPlayingEmote.HasValue ||
            pawn.bIsSprinting.HasValue ||
            pawn.bIsWaitingForEmoteInteraction.HasValue ||
            pawn.bIsSlopeSliding.HasValue ||
            pawn.bIsSkydiving.HasValue ||
            pawn.bIsSkydivingFromLaunchPad.HasValue ||
            pawn.bIsSkydivingFromBus.HasValue ||
            pawn.bIsParachuteOpen.HasValue ||
            pawn.bIsParachuteForcedOpen.HasValue ||
            pawn.bIsDBNO.HasValue ||
            pawn.bIsInWaterVolume.HasValue;

        if (pawn.ReplicatedMovement != null || hasFlags)
        {
            var newLocation = new PlayerMovement
            {
                ReplicatedMovement = pawn.ReplicatedMovement,
                ReplicatedWorldTimeSeconds = ReplicatedWorldTimeSeconds,
                ReplicatedWorldTimeSecondsDouble = ReplicatedWorldTimeSecondsDouble,
                LastUpdateTime = pawn.ReplayLastTransformUpdateTimeStamp,
                bIsCrouched = pawn.bIsCrouched,
                bIsInAnyStorm = pawn.bIsInAnyStorm,
                bIsZiplining = pawn.bIsZiplining,
                bIsTargeting = pawn.bIsTargeting,
                bIsHonking = pawn.bIsHonking,
                bIsJumping = pawn.bIsJumping,
                bIsPlayingEmote = pawn.bIsPlayingEmote,
                bIsSprinting = pawn.bIsSprinting,
                bIsWaitingForEmoteInteraction = pawn.bIsWaitingForEmoteInteraction,
                bIsSlopeSliding = pawn.bIsSlopeSliding,
                bIsSkydiving = pawn.bIsSkydiving,
                bIsSkydivingFromLaunchPad = pawn.bIsSkydivingFromLaunchPad,
                bIsSkydivingFromBus = pawn.bIsSkydivingFromBus,
                bIsParachuteOpen = pawn.bIsParachuteOpen,
                bIsParachuteForcedOpen = pawn.bIsParachuteForcedOpen,
                bIsDBNO = pawn.bIsDBNO,
                bIsInWaterVolume = pawn.bIsInWaterVolume,
            };
            playerState.Locations.Add(newLocation);
        }

    }

    public void UpdateInventory(uint channelIndex, FortInventory fortInventory)
    {
        if (!_inventories.TryGetValue(channelIndex, out var inventory))
        {
            // TODO updates for unknown parent inventory !?
            // TODO receive inventory for some random channel without replaypawn...?
            if (!fortInventory.ReplayPawn.HasValue)
            {
                return;
            }

            inventory = new Inventory()
            {
                Id = channelIndex,
                ReplayPawn = fortInventory.ReplayPawn
            };
            _inventories[channelIndex] = inventory;
        }

        if (fortInventory.ReplayPawn > 0)
        {
            inventory.ReplayPawn = fortInventory.ReplayPawn;
        }

        if (!inventory.PlayerId.HasValue)
        {
            if (TryGetPlayerDataFromActor(inventory.ReplayPawn.GetValueOrDefault(), out var playerData))
            {
                inventory.PlayerId = playerData.Id;
                inventory.PlayerName = playerData.PlayerId;
                playerData.InventoryId = inventory.Id;
            }
        }

        if (!fortInventory.A.HasValue)
        {
            return;
        }

        var inventoryItem = new InventoryItem()
        {
            Count = fortInventory.Count,
            ItemDefinition = fortInventory.ItemDefinition?.Name,
            OrderIndex = fortInventory.OrderIndex,
            Durability = fortInventory.Durability,
            Level = fortInventory.Level,
            LoadedAmmo = fortInventory.LoadedAmmo,
            A = fortInventory.A,
            B = fortInventory.B,
            C = fortInventory.C,
            D = fortInventory.D
        };
        inventory.Items.Add(inventoryItem);
    }

    public void UpdateWeapon(uint channelIndex, BaseWeapon weapon)
    {
        if (!_weapons.TryGetValue(channelIndex, out var newWeapon))
        {
            if (!_unknownWeapons.TryGetValue(channelIndex, out newWeapon))
            {
                newWeapon = new WeaponData();
                _weapons[channelIndex] = newWeapon;
            }
            else
            {
                _unknownWeapons.Remove(channelIndex);
            }
        }

        newWeapon.bIsEquippingWeapon ??= weapon.bIsEquippingWeapon;
        newWeapon.bIsReloadingWeapon ??= weapon.bIsReloadingWeapon;
        newWeapon.WeaponLevel ??= weapon.WeaponLevel;
        newWeapon.AmmoCount ??= weapon.AmmoCount;
        newWeapon.LastFireTimeVerified ??= weapon.LastFireTimeVerified;
        newWeapon.A ??= weapon.A;
        newWeapon.B ??= weapon.B;
        newWeapon.C ??= weapon.C;
        newWeapon.D ??= weapon.D;
        newWeapon.WeaponName ??= weapon.WeaponData?.Name;
    }

    public void UpdateSafeZones(SafeZoneIndicator safeZone)
    {
        if (safeZone.SafeZoneStartShrinkTime <= 0 && safeZone.SafeZoneFinishShrinkTime <= 0)
        {
            return;
        }

        MapData.SafeZones.Add(new SafeZone(safeZone));
    }

    public void UpdateLlama(uint channelIndex, SupplyDropLlama supplyDropLlama)
    {
        if (!_llamas.TryGetValue(channelIndex, out var llama))
        {
            llama = new Llama(channelIndex, supplyDropLlama);
            MapData.Llamas.Add(llama);
            _llamas.Add(channelIndex, llama);
            return;
        }

        llama.LandingLocation ??= supplyDropLlama.FinalDestination;

        if (supplyDropLlama.Looted)
        {
            llama.Looted = true;
            llama.LootedTime = ReplicatedWorldTimeSeconds;
            llama.LootedTimeDouble = ReplicatedWorldTimeSecondsDouble;
        }

        if (supplyDropLlama.bHasSpawnedPickups)
        {
            llama.HasSpawnedPickups = true;
        }
    }

    public void UpdateSupplyDrop(uint channelIndex, Models.NetFieldExports.SupplyDrop supplyDrop)
    {
        if (!_drops.TryGetValue(channelIndex, out var drop))
        {
            drop = new Models.SupplyDrop(channelIndex, supplyDrop);
            MapData.SupplyDrops.Add(drop);
            _drops.Add(channelIndex, drop);
            return;
        }

        if (supplyDrop.Opened)
        {
            drop.Looted = true;
            drop.LootedTime = ReplicatedWorldTimeSeconds;
            drop.LootedTimeDouble = ReplicatedWorldTimeSecondsDouble;
        }

        if (supplyDrop.BalloonPopped)
        {
            drop.BalloonPopped = true;
            drop.BalloonPoppedTime = ReplicatedWorldTimeSeconds;
            drop.BalloonPoppedTimeDouble = ReplicatedWorldTimeSecondsDouble;

        }

        if (supplyDrop.bHasSpawnedPickups)
        {
            drop.HasSpawnedPickups = true;
        }

        if (supplyDrop.LandingLocation != null)
        {
            drop.LandingLocation = supplyDrop.LandingLocation;
        }
    }

    public void UpdateRebootVan(uint channelIndex, SpawnMachineRepData spawnMachine)
    {
        if (!_rebootVans.TryGetValue(spawnMachine.SpawnMachineRepDataHandle, out var rebootVan))
        {
            rebootVan = new RebootVan(spawnMachine);
            MapData.RebootVans.Add(rebootVan);
            _rebootVans.Add(spawnMachine.SpawnMachineRepDataHandle, rebootVan);
            return;
        }
    }

    //public void UpdateExplosion(BroadcastExplosion explosion)
    //{
    //    // ¯\_(ツ)_/¯
    //}

    public void UpdatePoiManager(FortPoiManager poiManager)
    {
        MapData.GridCountX ??= poiManager.GridCountX;
        MapData.GridCountY ??= poiManager.GridCountY;
        MapData.WorldGridStart ??= poiManager.WorldGridStart;
        MapData.WorldGridEnd ??= poiManager.WorldGridEnd;
        MapData.WorldGridSpacing ??= poiManager.WorldGridSpacing;
        MapData.WorldGridTotalSize ??= poiManager.WorldGridTotalSize;

        // ignore PoiTagContainerTable since it is just a list of all POI...
    }

    //public void UpdateGameplayCue(uint channelIndex, GameplayCue gameplayCue)
    //{
    //    // ¯\_(ツ)_/¯
    //}
}
