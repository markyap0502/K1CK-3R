using System;
using System.Threading.Tasks;
using Kicker.Pvp;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Lives on the menu canvas; the persistent PvpNetworkSession owns all asynchronous work.
public sealed class MainMenuPvpPanel : MonoBehaviour
{
    [SerializeField] private MainMenuController menu;
    [SerializeField] private GameObject panel;
    [SerializeField] private GameObject connectionControls;
    [SerializeField] private GameObject roomControls;
    [SerializeField] private TMP_InputField codeInput;
    [SerializeField] private TMP_InputField roomCodeInput;
    [SerializeField] private TMP_Text roomHint;
    [SerializeField] private TMP_Text statusLabel;
    [SerializeField] private TMP_Text errorLabel;
    [SerializeField] private Button hostButton;
    [SerializeField] private Button joinButton;
    [SerializeField] private Button copyButton;
    [SerializeField] private Button startButton;
    [SerializeField] private Button backButton;
    private bool closing;
    private bool showingRoom;
    private string localError;
    private float copiedUntil;
    private bool copying, manualCopy;

    private void Awake()
    {
        hostButton.onClick.AddListener(Host);
        joinButton.onClick.AddListener(Join);
        copyButton.onClick.AddListener(CopyCode);
        startButton.onClick.AddListener(StartMatch);
        backButton.onClick.AddListener(Back);
        codeInput.onSubmit.AddListener(_ => { if (joinButton.interactable) Join(); });
        codeInput.onValueChanged.AddListener(_ => localError = null);
    }

    public void Open()
    {
        localError = null;
        Refresh();
        Select(PvpNetworkSession.Instance != null && PvpNetworkSession.Instance.Room != null ? copyButton : hostButton);
    }

    private void Update()
    {
        if (panel.activeInHierarchy) Refresh();
    }

    private void Refresh()
    {
        var session = PvpNetworkSession.Instance;
        bool hasRoom = session != null && session.Room != null;
        bool busy = closing || session != null && session.Busy;
        connectionControls.SetActive(!hasRoom);
        roomControls.SetActive(hasRoom);
        if (hasRoom != showingRoom)
        {
            showingRoom = hasRoom;
            copying = false; manualCopy = false; copiedUntil = 0f;
            Select(hasRoom ? copyButton : hostButton);
        }
        hostButton.interactable = !busy;
        joinButton.interactable = !busy && codeInput.text.Trim().Length >= 4;
        codeInput.interactable = !busy;
        backButton.interactable = !closing && (session == null || !session.Transitioning);
        backButton.GetComponentInChildren<TMP_Text>().text = closing ? "LEAVING..." :
            hasRoom ? "LEAVE ROOM" : busy ? "CANCEL" : "BACK";
        errorLabel.text = localError ?? (session != null ? session.Error : null) ?? string.Empty;
        if (hasRoom)
        {
            var room = session.Room;
            if (roomCodeInput.text != room.Code) roomCodeInput.SetTextWithoutNotify(room.Code);
            copyButton.interactable = !busy && !copying;
            copyButton.GetComponentInChildren<TMP_Text>().text = copying ? "COPYING..." : manualCopy ? "SELECT CODE" : Time.unscaledTime < copiedUntil ? "COPIED!" : "COPY CODE";
            roomHint.gameObject.SetActive(string.IsNullOrEmpty(errorLabel.text));
            roomHint.text = manualCopy ? "Select the code, then press Ctrl+C / Cmd+C to copy."
                : WebPlayController.IsWebPlayer && room.IsHost
                    ? "HOST: KEEP THIS GAME TAB ACTIVE DURING MATCHES.\nClick the room code to select and copy it."
                    : "Click the room code to select and copy it.";
            startButton.gameObject.SetActive(room.IsHost);
            startButton.interactable = session.CanStart;
            statusLabel.text = busy ? session.Status : room.IsHost
                ? (session.CanStart ? "2 / 2 PLAYERS CONNECTED\nReady to enter the arena." : "1 / 2 PLAYERS CONNECTED\nShare the code and wait for your opponent.")
                : "CONNECTED TO HOST\nWaiting for the host to enter the arena...";
            if (!busy && !string.IsNullOrEmpty(PvpNetworkSession.DisconnectReason))
                statusLabel.text = "ROOM DISCONNECTED\nLeave this room to connect again.";
        }
        else statusLabel.text = busy && session != null ? session.Status : "Private 1v1 • Best of three\nHost a room or enter your friend's code.";
    }

    private async void Host() => await Connect(true);
    private async void Join() => await Connect(false);

    private static void Select(Button button)
    {
        if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(button.gameObject);
    }

    private async Task Connect(bool host)
    {
        if (closing) return;
        localError = null;
        try
        {
            var session = PvpNetworkSession.Prepare();
            if (host) await session.CreateRoomAsync();
            else await session.JoinRoomAsync(codeInput.text);
        }
        catch (Exception) { if (this != null) localError = "The connection could not start. Please try again."; }
        if (this != null) Refresh();
    }

    private async void StartMatch()
    {
        var session = PvpNetworkSession.Instance;
        if (session != null) await session.StartRoomMatchAsync();
    }

    private void CopyCode()
    {
        var session = PvpNetworkSession.Instance;
        if (session == null || session.Room == null) return;
        if (manualCopy) { SelectRoomCode(); return; }
        string code = session.Room.Code;
        copying = true;
        WebPlayController.CopyText(code, copied =>
        {
            if (this == null || PvpNetworkSession.Instance != session || session.Room == null || session.Room.Code != code) return;
            copying = false;
            manualCopy = !copied;
            if (copied) copiedUntil = Time.unscaledTime + 2f;
            else SelectRoomCode();
        });
    }

    private void SelectRoomCode()
    {
        roomCodeInput.Select();
        roomCodeInput.ActivateInputField();
        roomCodeInput.selectionAnchorPosition = 0;
        roomCodeInput.selectionFocusPosition = roomCodeInput.text.Length;
    }

    public async void Back()
    {
        if (closing) return;
        var session = PvpNetworkSession.Instance;
        if (session != null && session.Transitioning) return;
        closing = true;
        Refresh();
        if (session != null) await session.CloseAsync();
        if (this == null) return;
        closing = false;
        menu.ShowPlay();
    }
}
