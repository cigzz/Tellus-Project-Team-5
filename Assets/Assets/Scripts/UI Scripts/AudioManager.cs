using UnityEngine;
using UnityEngine.Audio;
using UnityEngine.SceneManagement;

///Plays music and sound effects and applies saved volumes to the mixer
public class AudioManager : MonoBehaviour
{
    public static AudioManager instance;

    public AudioMixer mixer;
    public AudioSource musicSource;
    public AudioSource sfxSource;

    [Header("Music")]
    public AudioClip titleMusic;
    public AudioClip gameMusic;

    [Header("Common sounds")]
    public AudioClip buttonClick;

    void Awake()
    {
        //Replace the manager carried over from the previous scene
        if (instance != null && instance != this)
        {
            Destroy(instance.gameObject);
        }

        instance = this;
        DontDestroyOnLoad(gameObject);
    }

    void Start()
    {
        //Mixer values are ignored if set during Awake
        SetVolume("MasterVolume", PlayerPrefs.GetFloat("MasterVolume", 1f));
        SetVolume("MusicVolume", PlayerPrefs.GetFloat("MusicVolume", 1f));
        SetVolume("SFXVolume", PlayerPrefs.GetFloat("SFXVolume", 1f));

        //Title music on the start menu, game music everywhere else
        if (SceneManager.GetActiveScene().name == "Start Menu")
        {
            PlayMusic(titleMusic);
        }
        else
        {
            PlayMusic(gameMusic);
        }
    }

    public void PlayMusic(AudioClip clip)
    {
        if (clip == null) return;
        musicSource.clip = clip;
        musicSource.Play();
    }

    public void SetVolume(string parameterName, float value)
    {
        //Convert 0-1 to decibels, 0 is clamped to avoid Log10(0)
        float safeValue = Mathf.Max(value, 0.0001f);
        mixer.SetFloat(parameterName, Mathf.Log10(safeValue) * 20f);
    }

    public void PlaySFX(AudioClip clip)
    {
        if (clip == null) return;
        sfxSource.PlayOneShot(clip);
    }

    public void PlayButtonClickSFX(AudioClip customClip)
    {
        //Use the button's own sound if it has one
        if (customClip != null)
        {
            PlaySFX(customClip);
        }
        else
        {
            PlaySFX(buttonClick);
        }
    }
}
