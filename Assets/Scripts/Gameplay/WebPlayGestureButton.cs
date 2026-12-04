using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public sealed class WebPlayGestureButton : MonoBehaviour, IPointerDownHandler
{
    public void OnPointerDown(PointerEventData data)
    {
        if (data.button != PointerEventData.InputButton.Left) return;
        var view = GetComponentInParent<WebPlayView>();
        if (view != null) view.RequestInteraction();
        else if (WebPlayController.IsWebPlayer)
        {
            // Resume immediately on down; its hidden panel cannot issue a second click on mouse-up.
            var button = GetComponent<Button>();
            if (button != null && button.IsInteractable()) button.onClick.Invoke();
        }
    }
}
