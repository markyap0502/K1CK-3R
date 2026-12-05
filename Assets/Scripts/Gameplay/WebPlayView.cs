using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed class WebPlayView : MonoBehaviour
{
    [SerializeField] private GameObject promptRoot;
    [SerializeField] private TMP_Text heading, message, actionLabel, hostReminder;
    [SerializeField] private Button actionButton;
    [SerializeField] private Button pauseButton;
    private WebPlayController owner;
    public Button ActionButton => actionButton;

    public void Initialize(WebPlayController controller)
    {
        owner = controller;
        actionButton.onClick.AddListener(RequestInteraction);
        pauseButton.onClick.AddListener(controller.OpenPauseMenu);
    }

    public void RequestInteraction()
    {
        if (owner != null) owner.AcceptInteraction();
    }

    public void Show(bool gameplay, bool first, bool multiplayer)
    {
        promptRoot.SetActive(true);
        heading.text = first ? "K1CK-3R" : "READY TO CONTINUE?";
        actionLabel.text = first ? "CLICK TO PLAY" : "CLICK TO RESUME";
        message.text = !gameplay ? "Click to enable sound and controls."
            : multiplayer ? "Click to capture the mouse. Esc opens pause.\nThe match continues while this screen is open."
            : "Click to capture the mouse and resume.\nPress Esc for the pause menu.";
    }

    public void Hide() => promptRoot.SetActive(false);
    public void SetHostReminder(bool visible) => hostReminder.gameObject.SetActive(visible);
    public void SetPauseAvailable(bool visible) => pauseButton.gameObject.SetActive(visible);
}
