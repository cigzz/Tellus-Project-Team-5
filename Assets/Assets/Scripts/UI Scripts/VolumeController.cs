using UnityEngine;
using UnityEngine.UI;

public class VolumeController : MonoBehaviour
{
    public Scrollbar masterScrollbar;
    public Scrollbar musicScrollbar;
    public Scrollbar sfxScrollbar;

    void Start()
    {
        //Load volumes
        masterScrollbar.value = PlayerPrefs.GetFloat("MasterVolume", 1f);
        musicScrollbar.value = PlayerPrefs.GetFloat("MusicVolume", 1f);
        sfxScrollbar.value = PlayerPrefs.GetFloat("SFXVolume", 1f);

        masterScrollbar.onValueChanged.AddListener(SetMasterVolume);
        musicScrollbar.onValueChanged.AddListener(SetMusicVolume);
        sfxScrollbar.onValueChanged.AddListener(SetSFXVolume);
    }

    public void SetMasterVolume(float value)
    {
        PlayerPrefs.SetFloat("MasterVolume", value);
        AudioManager.instance.SetVolume("MasterVolume", value);
    }

    public void SetMusicVolume(float value)
    {
        PlayerPrefs.SetFloat("MusicVolume", value);
        AudioManager.instance.SetVolume("MusicVolume", value);
    }

    public void SetSFXVolume(float value)
    {
        PlayerPrefs.SetFloat("SFXVolume", value);
        AudioManager.instance.SetVolume("SFXVolume", value);
    }
}
