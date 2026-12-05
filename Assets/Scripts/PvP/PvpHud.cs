using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace Kicker.Pvp
{
    public sealed class PvpHud : MonoBehaviour
    {
        public static bool InputBlocked => WebPlayController.InputBlocked || instance != null && (instance.menuOpen || instance.resultOpen || instance.leaving || !instance.connected || instance.resumeFrame == Time.frameCount);
        public static bool MenuVisible => instance != null && (instance.menuOpen || instance.resultOpen || instance.leaving);
        private static PvpHud instance;
        [SerializeField] private GameObject hudRoot, resultRoot, pauseRoot;
        [SerializeField] private TMP_Text score, health, opponentHealth, status, timer, resultTitle, resultSubtitle, resultScore, resultHint;
        [SerializeField] private Slider power;
        [SerializeField] private Button resultQuit, pauseResume, pauseQuit;
        private bool menuOpen, resultOpen, leaving, connected;
        private Image powerFill;
        private int resumeFrame = -1;
        private void Awake()
        {
            instance = this; resultRoot.SetActive(false); pauseRoot.SetActive(false);
            resultQuit.onClick.AddListener(Quit); pauseQuit.onClick.AddListener(Quit); pauseResume.onClick.AddListener(Resume);
            if (WebPlayController.IsWebPlayer && pauseResume.GetComponent<WebPlayGestureButton>() == null)
                pauseResume.gameObject.AddComponent<WebPlayGestureButton>();
            powerFill = power.fillRect.GetComponent<Image>();
        }
        private void Update()
        {
            var match = PvpMatch.Instance; var local = PvpFighter.Local;
            connected = match != null && match.IsSpawned && local != null;
            bool disconnected = !string.IsNullOrEmpty(PvpNetworkSession.DisconnectReason);
            bool showResult = disconnected || connected && match.Phase.Value is PvpPhase.RoundResult or PvpPhase.MatchResult;
            if (showResult != resultOpen)
            {
                resultOpen = showResult; resultRoot.SetActive(showResult);
                if (showResult) { menuOpen = false; pauseRoot.SetActive(false); Select(resultQuit); }
                else if (!menuOpen) LockCursor();
            }
            if (!WebPlayController.PauseHandledThisFrame && !WebPlayController.InputBlocked && Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame && !resultOpen)
            { if (menuOpen) Resume(); else { menuOpen = true; pauseRoot.SetActive(true); Select(pauseResume); } }
            hudRoot.SetActive(!resultOpen && !menuOpen);
            if (disconnected)
            {
                resultTitle.text = "CONNECTION LOST"; resultSubtitle.text = PvpNetworkSession.DisconnectReason;
                resultScore.text = "MATCH ENDED"; resultHint.text = "RETURN TO THE MAIN MENU TO JOIN AGAIN."; return;
            }
            if (!connected)
            { status.text = "WAITING FOR A HOST / OPPONENT"; timer.text = "01:00"; score.text = "1V1  ·  BEST OF 3"; health.text = "HP 200"; opponentHealth.text = "OPPONENT  —"; return; }
            int slot = local.Slot.Value;
            bool ownReady = slot == 0 ? match.P1Ready.Value : match.P2Ready.Value;
            var opponent = slot >= 0 ? match.Fighters[1 - slot] : null;
            score.text = $"P1  {match.P1Wins.Value}  :  {match.P2Wins.Value}  P2";
            health.text = $"P{slot + 1}  HP {Mathf.CeilToInt(local.Health.Value):000}";
            opponentHealth.text = opponent != null ? $"OPPONENT  HP {Mathf.CeilToInt(opponent.Health.Value):000}" : "OPPONENT  —";
            float fraction = local.PowerFraction;
            power.SetValueWithoutNotify(fraction); powerFill.color = Color.Lerp(Color.green, Color.red, fraction);
            timer.text = match.Phase.Value == PvpPhase.SuddenDeath ? "SUDDEN DEATH" : match.Phase.Value is PvpPhase.Waiting or PvpPhase.Ready ? "01:00" : $"{Mathf.CeilToInt(match.Remaining) / 60:00}:{Mathf.CeilToInt(match.Remaining) % 60:00}";
            status.text = match.Phase.Value switch
            {
                PvpPhase.Waiting => "WAITING FOR OPPONENT",
                PvpPhase.Ready => ownReady ? "READY — WAITING FOR OPPONENT" : "KICK YOUR ELEVATOR BUTTONS TO READY",
                PvpPhase.Opening => "DOORS OPENING — GET READY",
                PvpPhase.SuddenDeath => "NEXT KICK KILLS. NEXT DEATH LOSES.",
                PvpPhase.Fighting => match.EdgesDropped.Value ? "EDGE PITS OPEN — STAY IN THE CENTER" : "EDGES DROP WITH 30 SECONDS LEFT",
                _ => ""
            };
            if (!resultOpen) return;
            bool won = match.Winner.Value == slot;
            bool final = match.Phase.Value == PvpPhase.MatchResult;
            resultTitle.text = final ? won ? "YOU WIN" : "YOU LOSE" : won ? "ROUND WON" : "ROUND LOST";
            resultTitle.color = won ? new Color(1f, 0.8f, 0.2f) : new Color(1f, 0.25f, 0.15f);
            resultSubtitle.text = match.Forfeit.Value ? "OPPONENT DISCONNECTED — FORFEIT" : final ? "BEST OF THREE COMPLETE" : "FIRST TO TWO ROUND WINS";
            resultScore.text = $"P1  {match.P1Wins.Value}  —  {match.P2Wins.Value}  P2";
            resultHint.text = final ? "MATCH COMPLETE" : $"NEXT ROUND IN {Mathf.CeilToInt(match.Remaining)} — KICK TO READY AGAIN";
        }
        private void Resume() { menuOpen = false; pauseRoot.SetActive(false); resumeFrame = Time.frameCount; LockCursor(); }
        public static void ToggleBrowserPause(bool forceOpen)
        {
            if (instance == null || instance.resultOpen || instance.leaving) return;
            if (instance.menuOpen && !forceOpen) instance.Resume();
            else
            {
                instance.menuOpen = true;
                instance.pauseRoot.SetActive(true);
                instance.Select(instance.pauseResume);
            }
        }
        private void Select(Button button)
        {
            Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(button.gameObject);
        }
        private static void LockCursor() { Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false; }
        private void Quit()
        {
            if (leaving) return; leaving = true;
            if (PvpNetworkSession.Instance != null) PvpNetworkSession.Instance.LeaveToMenu(); else GameSceneManager.Instance.GoToMainMenu();
        }
        private void OnDestroy() { if (instance == this) instance = null; }
    }
}
