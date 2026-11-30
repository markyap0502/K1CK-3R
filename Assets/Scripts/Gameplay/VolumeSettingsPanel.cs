using TMPro;
using UnityEngine;
using UnityEngine.UI;

[DisallowMultipleComponent]
public sealed class VolumeSettingsPanel : MonoBehaviour
{
    [SerializeField] private Slider masterSlider;
    [SerializeField] private Slider musicSlider;
    [SerializeField] private Slider effectsSlider;
    [SerializeField] private TMP_Text masterValue;
    [SerializeField] private TMP_Text musicValue;
    [SerializeField] private TMP_Text effectsValue;

    private GameSceneManager services;

    private void Awake()
    {
        Bind(masterSlider, GameAudioChannel.Master);
        Bind(musicSlider, GameAudioChannel.Music);
        Bind(effectsSlider, GameAudioChannel.Sfx);
    }

    private void Bind(Slider slider, GameAudioChannel channel)
    {
        slider.minValue = 0f;slider.maxValue = 1f;slider.wholeNumbers = false;
        slider.onValueChanged.AddListener(value => GameSceneManager.Instance.SetVolume(channel, value));
    }

    private void OnEnable()
    {
        services = GameSceneManager.Instance;
        services.VolumeChanged += RefreshChannel;
        RefreshChannel(GameAudioChannel.Master, services.GetVolume(GameAudioChannel.Master));
        RefreshChannel(GameAudioChannel.Music, services.GetVolume(GameAudioChannel.Music));
        RefreshChannel(GameAudioChannel.Sfx, services.GetVolume(GameAudioChannel.Sfx));
    }

    private void RefreshChannel(GameAudioChannel channel, float value)
    {
        Slider slider = channel == GameAudioChannel.Master ? masterSlider : channel == GameAudioChannel.Music ? musicSlider : effectsSlider;
        TMP_Text label = channel == GameAudioChannel.Master ? masterValue : channel == GameAudioChannel.Music ? musicValue : effectsValue;
        slider.SetValueWithoutNotify(value);
        if (label != null) label.text = Mathf.RoundToInt(value * 100f) + "%";
    }

    private void OnDisable()
    {
        if (services != null) services.VolumeChanged -= RefreshChannel;
        PlayerPrefs.Save();
    }
}
