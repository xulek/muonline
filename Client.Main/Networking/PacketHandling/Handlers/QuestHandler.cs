using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Client.Main.Controls.UI;
using Client.Main.Core.Client;
using Client.Main.Core.Utilities;
using Client.Main.Data;
using Client.Main.Models;
using Client.Main.Networking.Services;
using Client.Main.Scenes;
using Microsoft.Extensions.Logging;
using MUnique.OpenMU.Network.Packets.ServerToClient;
using QuestStatePacket = MUnique.OpenMU.Network.Packets.ServerToClient.QuestState;

namespace Client.Main.Networking.PacketHandling.Handlers
{
    /// <summary>
    /// Handles the Season 6 quest system (C1/C2 F6). NPC flow (OpenMU): AvailableQuests (0A) → player picks one →
    /// QuestSelectRequest → QuestStepInfo with the starting number (0B) → accept/refuse (QuestProceedRequest) →
    /// QuestStepInfo + QuestProgress (0C). Picking an already active quest answers with QuestProgress, which offers
    /// the completion (QuestCompletionRequest → 0D) when all conditions are met.
    /// Optional local text uses the same group/step pair as the server.
    /// </summary>
    public class QuestHandler : IGamePacketHandler
    {
        private const int MaxConditions = 5; // fixed slots of QuestProgress / QuestState
        private const int MaxRewards = 5;

        private readonly ILogger<QuestHandler> _logger;
        private readonly CharacterService _characterService;

        public QuestLog Quests { get; } = new();

        public QuestHandler(ILoggerFactory loggerFactory, CharacterService characterService)
        {
            _logger = loggerFactory.CreateLogger<QuestHandler>();
            _characterService = characterService;
        }

        [PacketHandler(0xF6, 0x03)] // QuestEventResponse
        public Task HandleQuestEventResponseAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < QuestEventResponse.Length)
                {
                    _logger.LogWarning("QuestEventResponse too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                QuestEventResponse response = packet; // implicit conversion does not rewrite the header
                var quests = new[] { response[0], response[1] }.Select(q => new QuestLog.QuestId(q.Group, q.Number)).ToList();
                _logger.LogInformation("QuestEventResponse: {Quests}", string.Join(", ", quests));
                MuGame.ScheduleOnMainThread(() =>
                {
                    Quests.EventQuests.Clear();
                    Quests.EventQuests.AddRange(quests);
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing QuestEventResponse packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF6, 0x0A)] // AvailableQuests
        public Task HandleAvailableQuestsAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < AvailableQuests.GetRequiredSize(0))
                {
                    _logger.LogWarning("AvailableQuests too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                AvailableQuests list = packet;
                int count = list.QuestCount;
                if (packet.Length != AvailableQuests.GetRequiredSize(count))
                    return Task.CompletedTask;
                var quests = Enumerable.Range(0, count).Select(i => new QuestLog.QuestId(list[i].Group, list[i].Number)).ToList();
                ushort npc = list.QuestNpcNumber;

                MuGame.ScheduleOnMainThread(() =>
                {
                    Quests.AvailableQuestsNpc = npc;
                    Quests.AvailableQuests.Clear();
                    Quests.AvailableQuests.AddRange(quests);
                    Quests.SelectedQuest = null;
                    if (quests.Count == 0)
                    {
                        ShowSystemMessage($"{NpcDatabase.GetNpcName(npc)} has no quests for you right now.");
                        _ = _characterService.SendCloseNpcRequestAsync();
                        return;
                    }

                    ShowAvailableQuest(0);
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing AvailableQuests packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF6, 0x0B)] // QuestStepInfo
        public Task HandleQuestStepInfoAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < QuestStepInfo.Length)
                {
                    _logger.LogWarning("QuestStepInfo too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                QuestStepInfo info = packet;
                ushort step = info.QuestStepNumber;
                ushort group = info.QuestGroup;

                MuGame.ScheduleOnMainThread(() =>
                {
                    Quests.LastStepByGroup[group] = step;
                    if (Quests.SelectedQuest is { } selected && selected.Group == group)
                    {
                        Quests.SelectedQuest = null;
                        if (selected.Number != step)
                        {
                            ShowSystemMessage(QuestText.Dialogue(new(group, step)));
                            return;
                        }

                        ShowOffer(selected, QuestText.Dialogue(selected, offer: true));
                        return;
                    }

                    ShowSystemMessage(QuestText.Dialogue(new(group, step)));
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing QuestStepInfo packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF6, 0x0C)] // QuestProgress (C1) and QuestProgressExtended (C2)
        public Task HandleQuestProgressAsync(Memory<byte> packet)
        {
            try
            {
                var quest = ParseQuest(packet, out ushort group);
                if (group == ushort.MaxValue)
                {
                    _logger.LogWarning("QuestProgress too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                MuGame.ScheduleOnMainThread(() =>
                {
                    bool answersSelection = Quests.SelectedQuest?.Group == group;
                    if (answersSelection) Quests.SelectedQuest = null;
                    if (quest == null)
                    {
                        // The server sends only the group when there is no active quest in it.
                        Quests.ActiveQuests.Remove(group);
                        return;
                    }

                    Quests.ActiveQuests[group] = quest;
                    string text = Describe(quest);
                    ShowSystemMessage(text);

                    if (answersSelection && quest.AllConditionsMet)
                    {
                        RequestDialog.Show(
                            text + "\nComplete this quest?",
                            onAccept: () => _ = _characterService.SendQuestCompletionRequestAsync(quest.Id.Number, quest.Id.Group),
                            acceptText: "Complete",
                            rejectText: "Close");
                    }
                    else if (answersSelection)
                    {
                        RequestDialog.ShowInfo(text);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing QuestProgress packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF6, 0x0D)] // QuestCompletionResponse
        public Task HandleQuestCompletionResponseAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < QuestCompletionResponse.Length)
                {
                    _logger.LogWarning("QuestCompletionResponse too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                QuestCompletionResponse response = packet;
                ushort number = response.QuestNumber;
                ushort group = response.QuestGroup;
                byte result = packet.Span[8]; // Some servers include a failure reason in this byte.

                MuGame.ScheduleOnMainThread(() =>
                {
                    if (result == 1)
                    {
                        if (Quests.ActiveQuests.TryGetValue(group, out var active) && active.Id.Number == number)
                            Quests.ActiveQuests.Remove(group);
                        ShowSystemMessage($"Quest {group}/{number} completed.");
                        if (_characterService.IsNpcDialogOpen)
                        {
                            _ = _characterService.SendAvailableQuestsRequestAsync(); // follow-up quests of the NPC
                        }

                        return;
                    }

                    ShowSystemMessage(result switch
                    {
                        2 => $"Quest {group}/{number} can't be completed: the Zen reward would exceed the Zen limit.",
                        3 => $"Quest {group}/{number} can't be completed: the inventory has no room for the rewards.",
                        _ => $"Quest {group}/{number} is not completed yet.",
                    });
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing QuestCompletionResponse packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF6, 0x0F)] // QuestCancelled
        public Task HandleQuestCancelledAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < QuestCancelled.Length)
                {
                    _logger.LogWarning("QuestCancelled too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                ushort group = ((QuestCancelled)packet).QuestGroup; // the number is always 0 here
                MuGame.ScheduleOnMainThread(() =>
                {
                    Quests.ActiveQuests.Remove(group);
                    ShowSystemMessage($"Quest {group} was cancelled.");
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing QuestCancelled packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF6, 0x1A)] // QuestStateList: after entering the game and on ActiveQuestListRequest
        public Task HandleQuestStateListAsync(Memory<byte> packet)
        {
            try
            {
                if (packet.Length < QuestStateList.GetRequiredSize(0))
                {
                    _logger.LogWarning("QuestStateList too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                QuestStateList list = packet;
                int count = list.QuestCount;
                if (packet.Length != QuestStateList.GetRequiredSize(count))
                    return Task.CompletedTask;
                var quests = Enumerable.Range(0, count).Select(i => new QuestLog.QuestId(list[i].Group, list[i].Number)).ToList();

                MuGame.ScheduleOnMainThread(() =>
                {
                    // The list carries ids only; conditions and rewards come with QuestState (F6 1B) per quest.
                    foreach (var group in Quests.ActiveQuests.Keys.Where(g => quests.All(q => q.Group != g)).ToList())
                        Quests.ActiveQuests.Remove(group);
                    foreach (var id in quests)
                    {
                        if (!Quests.ActiveQuests.TryGetValue(id.Group, out var known) || known.Id != id)
                            Quests.ActiveQuests[id.Group] = new QuestLog.Quest(id, [], []);
                        _ = _characterService.SendQuestStateRequestAsync(id.Number, id.Group);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing QuestStateList packet.");
            }

            return Task.CompletedTask;
        }

        [PacketHandler(0xF6, 0x1B)] // QuestState (C1) and QuestStateExtended (C2)
        public Task HandleQuestStateAsync(Memory<byte> packet)
        {
            try
            {
                var quest = ParseQuest(packet, out ushort group);
                if (group == ushort.MaxValue)
                {
                    _logger.LogWarning("QuestState too short: {Length}", packet.Length);
                    return Task.CompletedTask;
                }

                // Answer of the quest window's QuestStateRequest; kept for a quest window, no message.
                MuGame.ScheduleOnMainThread(() =>
                {
                    if (quest == null)
                        Quests.ActiveQuests.Remove(group);
                    else
                        Quests.ActiveQuests[group] = quest;
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error parsing QuestState packet.");
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// Reads QuestProgress/QuestState (same layout, OpenMU writes both with the same code) and their C2 extended
        /// variants (wider condition/reward structs). Returns null when the group has no active quest;
        /// group is ushort.MaxValue when the packet is too short.
        /// </summary>
        private static QuestLog.Quest ParseQuest(Memory<byte> packet, out ushort group)
        {
            group = ushort.MaxValue;
            if (packet.IsEmpty)
                return null;

            bool extended = packet.Span[0] is 0xC2 or 0xC4;
            var conditions = new List<QuestLog.Condition>();
            var rewards = new List<QuestLog.Reward>();
            ushort number;
            if (extended)
            {
                if (packet.Length < QuestStateExtended.Length) return null;
                QuestStateExtended p = packet;
                group = p.QuestGroup;
                number = p.QuestNumber;
                for (int i = 0; i < Math.Min((int)p.ConditionCount, MaxConditions); i++)
                {
                    var c = p.GetQuestConditionExtended(i);
                    conditions.Add(new(c.Type, c.RequirementId, c.RequiredCount, c.CurrentCount));
                }

                for (int i = 0; i < Math.Min((int)p.RewardCount, MaxRewards); i++)
                {
                    var r = p.GetQuestRewardExtended(i);
                    rewards.Add(new(r.Type, r.RewardId, r.RewardCount,
                        r.Type == RewardType.Item ? r.RewardedItemData.ToArray() : null));
                }
            }
            else
            {
                if (packet.Length < QuestStatePacket.Length) return null;
                QuestStatePacket p = packet;
                group = p.QuestGroup;
                number = p.QuestNumber;
                for (int i = 0; i < Math.Min((int)p.ConditionCount, MaxConditions); i++)
                {
                    var c = p.GetQuestCondition(i);
                    conditions.Add(new(c.Type, c.RequirementId, c.RequiredCount, c.CurrentCount));
                }

                for (int i = 0; i < Math.Min((int)p.RewardCount, MaxRewards); i++)
                {
                    var r = p.GetQuestReward(i);
                    rewards.Add(new(r.Type, r.RewardId, r.RewardCount,
                        r.Type == RewardType.Item ? r.RewardedItemData.ToArray() : null));
                }
            }

            if (number == 0 && conditions.Count == 0 && rewards.Count == 0)
                return null;

            return new QuestLog.Quest(new QuestLog.QuestId(group, number), conditions, rewards);
        }

        private void ShowOffer(QuestLog.QuestId id, string text)
        {
            // Paginate the narrative without treating Next as a server action.
            const int pageLength = 300;
            int split = text.Length > pageLength ? text.LastIndexOfAny(new[] { ' ', '\n' }, pageLength) : -1;
            if (text.Length > pageLength && split <= 0) split = pageLength;
            RequestDialog.Show(split > 0 ? text[..split] : text,
                onAccept: () =>
                {
                    if (split > 0)
                        MuGame.ScheduleOnMainThread(() => ShowOffer(id, text[split..].TrimStart()));
                    else
                        _ = _characterService.SendQuestProceedRequestAsync(id.Number, id.Group, accept: true);
                },
                onReject: () => _ = _characterService.SendQuestProceedRequestAsync(id.Number, id.Group, accept: false),
                acceptText: split > 0 ? "Next" : "Accept",
                rejectText: "Refuse");
        }

        private void ShowAvailableQuest(int index)
        {
            var quests = Quests.AvailableQuests;
            if (index >= quests.Count) return;

            var quest = quests[index];
            bool last = index == quests.Count - 1;
            RequestDialog.Show(
                $"{NpcDatabase.GetNpcName(Quests.AvailableQuestsNpc)} - quest {index + 1} of {quests.Count}\n{QuestText.Title(quest)}",
                onAccept: () => SelectQuest(quest),
                onReject: last
                    ? () => _ = _characterService.SendCloseNpcRequestAsync()
                    : () => MuGame.ScheduleOnMainThread(() => ShowAvailableQuest(index + 1)),
                acceptText: "Select",
                rejectText: last ? "Close" : "Next");
        }

        /// <summary>The player picked a quest of the NPC list (Number is its starting number).</summary>
        public void SelectQuest(QuestLog.QuestId quest)
        {
            Quests.SelectedQuest = quest;
            _ = _characterService.SendQuestSelectRequestAsync(quest.Number, quest.Group);
        }

        private static string Describe(QuestLog.Quest quest)
        {
            var parts = quest.Conditions.Select(c => $"{QuestLog.ConditionText(c)} {c.CurrentCount}/{c.RequiredCount}").ToList();
            string text = QuestText.Title(quest.Id) + ": " + (parts.Count > 0 ? string.Join(", ", parts) : "no conditions");
            if (quest.Rewards.Count > 0)
                text += ". Reward: " + string.Join(", ", quest.Rewards.Select(QuestLog.RewardText));
            return text;
        }

        private static void ShowSystemMessage(string text)
            => (MuGame.Instance?.ActiveScene as GameScene)?.ChatLog?.AddMessage("System", text, MessageType.System);
    }
}
