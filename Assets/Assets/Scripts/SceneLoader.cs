using UnityEngine;
using UnityEngine.SceneManagement;

//scene loading script for UI button actions
public class SceneLoader : MonoBehaviour
{
    private const string AdvisorSceneName = "Dynamic_UI";
    private const string AdvisorPrefabName = "GameAdvisor"; //Assets/Resources/GameAdvisor.prefab

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void RegisterSceneCallback()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;
        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        if (scene.name == AdvisorSceneName)
        {
            EnableGameAdvisor();
        }
    }

    public static void EnableGameAdvisor()
    {
        //don't spawn a second one if it already exists
        if (GameObject.Find(AdvisorPrefabName) != null) return;

        GameObject prefab = Resources.Load<GameObject>(AdvisorPrefabName);
        if (prefab == null)
        {
            Debug.LogError($"Prefab '{AdvisorPrefabName}' not found in a Resources folder.");
            return;
        }

        GameObject instance = Instantiate(prefab);
        instance.name = AdvisorPrefabName;
        instance.SetActive(true);
    }

    public void LoadScene(string sceneName)
    {
        SceneManager.LoadScene(sceneName);
    }

    public void LoadSceneByIndex(int buildIndex)
    {
        SceneManager.LoadScene(buildIndex);
    }

    public void QuitGame()
    {
        Application.Quit();
    }
}