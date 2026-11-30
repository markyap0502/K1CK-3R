using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[DisallowMultipleComponent]
[RequireComponent(typeof(Selectable))]
public sealed class UIInteractionSound : MonoBehaviour, IPointerDownHandler, IMoveHandler
{
    private Selectable control;
    private Button button;

    private void Awake()
    {
        control = GetComponent<Selectable>();
        button = control as Button;
        if (button != null) button.onClick.AddListener(PlayButtonClick);
    }

    private void PlayButtonClick()
    {
        if (enabled) GameSceneManager.Instance.PlayUIClick();
    }

    public void OnPointerDown(PointerEventData data)
    {
        if (button == null && enabled && data.button == PointerEventData.InputButton.Left && control.IsInteractable())
            GameSceneManager.Instance.PlayUIClick();
    }

    public void OnMove(AxisEventData data)
    {
        if (control is Slider && enabled && control.IsInteractable() &&
            (data.moveDir == MoveDirection.Left || data.moveDir == MoveDirection.Right))
            GameSceneManager.Instance.PlayUIClick();
    }

    private void OnDestroy()
    {
        if (button != null) button.onClick.RemoveListener(PlayButtonClick);
    }
}
