using System.Linq;
using System.Threading.Tasks;
using Client.Main.Core.Client;
using Client.Main.Controls.UI.Game.Common;
using Client.Main.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Xna.Framework;

namespace Client.Main.Controls.UI.Game.Party
{
    public class PartyPanelControl : UIControl
    {
        private const int VerticalSpacing = 3;
        private const double UpdateIntervalSeconds = 5.0;

        private PartyManager _partyManager;
        private readonly ILogger<PartyPanelControl> _logger;
        private CharacterState _characterState;

        private double _timeSinceLastUpdate = 0; // Timer
        private bool _hiddenByPlayer;

        internal void TogglePanel()
        {
            _hiddenByPlayer = Visible;
            Visible = !_hiddenByPlayer;
            if (Visible) BringToFront();
        }

        private bool IsSeason6 => UiThemeManager.CurrentId == UiThemeId.Season6;

        public PartyPanelControl()
        {
            _logger = MuGame.AppLoggerFactory.CreateLogger<PartyPanelControl>();
            Align = ControlAlign.Top | ControlAlign.Left;
            Visible = false;
            ApplyThemeLayout();
        }

        protected override void OnThemeChanged(UiThemeChangedEventArgs e)
        {
            base.OnThemeChanged(e);
            ApplyThemeLayout();
            // The rows apply their new height and default colors later in this event.
            if (Visible)
                MuGame.ScheduleOnMainThread(OnPartyUpdated);
        }

        private void ApplyThemeLayout()
        {
            Margin = IsSeason6
                ? new Margin { Top = 62, Left = 16 }
                : new Margin { Top = 58, Left = 12 };
        }

        public override async Task Load()
        {
            _partyManager = MuGame.Network.GetPartyManager();
            _characterState = MuGame.Network.GetCharacterState();

            if (_partyManager != null)
            {
                _partyManager.PartyUpdated += OnPartyUpdated;
                // A roster may have arrived while the world was loading.
                if (_partyManager.IsPartyActive())
                    MuGame.ScheduleOnMainThread(OnPartyUpdated);
            }
            await base.Load();
        }

        private void OnPartyUpdated()
        {
            if (_partyManager == null)
                return;

            _logger.LogDebug("PartyPanelControl.OnPartyUpdated fired.");
            var members = _partyManager.GetPartyMembers();
            _logger.LogDebug("Party contains {Count} members.", members.Count);

            // Rows have no identity of their own. Rebind the ordered members and resize only when needed.
            int rowCount = members.Count > 1 ? members.Count : 0;
            for (int i = Controls.Count - 1; i >= rowCount; i--)
                Controls[i].Dispose();

            if (members.Count <= 1)
            {
                _hiddenByPlayer = false;
                Visible = false;
                _logger.LogDebug("Party empty, hiding panel.");
                return;
            }

            Visible = !_hiddenByPlayer;
            int currentY = 0;
            int row = 0;
            // OpenMU places the party master in slot zero, including after a transfer.
            bool isLeader = members.Any(m => m.Index == 0 && IsCurrentPlayer(m));
            foreach (var member in members)
            {
                bool create = row >= Controls.Count;
                var memberControl = create ? new PartyMemberControl() : (PartyMemberControl)Controls[row];
                memberControl.Y = currentY;
                memberControl.UpdateData(member, IsCurrentPlayer(member), isLeader);
                if (create)
                {
                    Controls.Add(memberControl);
                    _ = memberControl.Initialize();
                }
                currentY += memberControl.ViewSize.Y + VerticalSpacing;
                row++;
            }
        }

        internal void RequestRemoval(PartyMemberInfo member)
        {
            // A roster refresh may have reassigned a slot while the button was pressed.
            var members = _partyManager?.GetPartyMembers();
            if (members == null || members.Count < 2 ||
                !members.Any(m => m.Index == member.Index && m.Name == member.Name) ||
                (!IsCurrentPlayer(member) && !members.Any(m => m.Index == 0 && IsCurrentPlayer(m))))
                return;

            _ = MuGame.Network?.GetCharacterService()?.SendPartyKickRequestAsync(member.Index);
        }

        private bool IsCurrentPlayer(PartyMemberInfo member)
        {
            if (_characterState == null)
                return false;

            if (!string.IsNullOrEmpty(member.Name) && !string.IsNullOrEmpty(_characterState.Name))
            {
                return string.Equals(member.Name, _characterState.Name, System.StringComparison.OrdinalIgnoreCase);
            }

            if (member.Id != 0 && _characterState.Id != 0)
            {
                return member.Id == _characterState.Id;
            }

            return false;
        }

        public override void Update(GameTime gameTime)
        {
            base.Update(gameTime);

            if (!Visible)
            {
                _timeSinceLastUpdate = 0;
                return;
            }

            _timeSinceLastUpdate += gameTime.ElapsedGameTime.TotalSeconds;

            if (_timeSinceLastUpdate >= UpdateIntervalSeconds)
            {
                _timeSinceLastUpdate = 0;
                _logger.LogTrace("PartyPanel timer elapsed. Requesting party list update.");

                var characterService = MuGame.Network?.GetCharacterService();
                if (characterService != null)
                {
                    _ = characterService.RequestPartyListAsync();
                }
            }
        }

        public override void Dispose()
        {
            if (_partyManager != null)
            {
                _partyManager.PartyUpdated -= OnPartyUpdated;
                _partyManager = null;
            }
            base.Dispose();
        }
    }
}
