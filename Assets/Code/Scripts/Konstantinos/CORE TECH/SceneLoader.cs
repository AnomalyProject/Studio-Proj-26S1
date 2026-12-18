using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine;
using System.Collections;
using System;
using PurrNet;

public class SceneLoader : NetworkBehaviour
{
    public static SceneLoader Instance { get; private set; }


    private AsyncOperation async;
    private bool isLoading = false;


    private float currentFakeProgress = 0f;

    [Header("Loading UI")]
    [SerializeField] private GameObject loadingScreen;
    [SerializeField] private Slider progressBar;

    [Header("Loading logic")]
    [SerializeField] private bool useRealLoading = true;
    [SerializeField] private float fakeLoadSpeed = 1.0f;
    [SerializeField] private float fakeLoadTime = 3.5f;
    // real loading will show the actual progress of the loading bar
    // fake loading will make will make the progress bar smoothly go up and stop at "99%" which will give the player that 'about to finish' feeling

    [Header("Events")]
    public Action OnLoadStarted;
    public Action<float> OnLoadProgress;
    [SerializeField] private bool showRealProgressOnAction = true; //fake progress bar progress will be used during false
    public Action OnLoadFinished;

    [Header("Debug")]
    [SerializeField] private bool debugLoadOnStart;
    [SerializeField] private string debugSceneToLoadOnStart;
    [SerializeField] private bool debugUseAsync;

    // scene validation
    private bool SceneExists(string sceneName)
    {
        for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++)
        {
            string path = SceneUtility.GetScenePathByBuildIndex(i);
            string name = System.IO.Path.GetFileNameWithoutExtension(path);
            if (name == sceneName) return true;
        }
        return false;
    }

    private bool SceneExists(int sceneIndex) => sceneIndex >= 0 && sceneIndex < SceneManager.sceneCountInBuildSettings;
    
    protected virtual void Awake()
    {
        // singleton pattern
        if (Instance != null & Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        DontDestroyOnLoad(gameObject);
        HideUI();
    }

    // Why: when a session stops, PurrNet briefly disables network scene objects, and Unity stops every
    // coroutine on a disabled object. A load that was running then (the host left to the menu mid-load)
    // never reached the end of PerformAsyncLoading, so isLoading stayed true and every later load was
    // refused: no loading screen until the game was restarted.
    private void OnDisable()
    {
        isLoading = false;
    }

    private IEnumerator Start()
    {
        yield return new WaitForSeconds(1); // wait a sec to avoid an infinite loop and freezing
        // debug Mode
        if (debugLoadOnStart)
        {
            if (!debugUseAsync) LoadScene(debugSceneToLoadOnStart);
            else LoadSceneWithAsync(debugSceneToLoadOnStart, true);
        }
    }

    public void LoadScene(string sceneName)
    {
        if (!SceneExists(sceneName))
        {
            Debug.LogError($"Scene '{sceneName}' does not exist!");
            return;
        }
        SceneManager.LoadScene(sceneName);
    }

    public void LoadScene(int sceneIndex)
    {
        if (!SceneExists(sceneIndex))
        {
            Debug.LogError($"Scene '{sceneIndex}' does not exist!");
            return;
        }
        SceneManager.LoadScene(sceneIndex);
    }

    #region async loading overloads
    public void LoadSceneWithAsync(string sceneName) => LoadSceneWithAsync(sceneName, true); // Just for ui element convinience
    public void LoadSceneWithAsync(int sceneIndex) => LoadSceneWithAsync(sceneIndex, true); // Just for ui element convinience
    public void LoadSceneWithAsync(string sceneName, bool showUI = true)
    {
        if (!SceneExists(sceneName))
        {
            Debug.LogError($"Scene '{sceneName}' does not exist!");
            return;
        }
        if (isLoading)
        {
            Debug.LogWarning("Already performing a loading a scene!");
            return;
        }
        StartCoroutine(LoadSceneAsyncEnumerator(sceneName, showUI));
    }
    public void LoadSceneWithAsync(int sceneIndex, bool showUI = true)
    {
        if (!SceneExists(sceneIndex))
        {
            Debug.LogError($"Scene '{sceneIndex}' does not exist!");
            return;
        }
        if (isLoading)
        {
            Debug.LogWarning("Already loading a scene!");
            return;
        }
        StartCoroutine(LoadSceneAsyncEnumerator(sceneIndex, showUI));
    }
    public void LoadSceneWithAsync(string sceneName, bool showUI = true, LoadSceneMode mode = LoadSceneMode.Single)
    {
        if (!SceneExists(sceneName))
        {
            Debug.LogError($"Scene '{sceneName}' does not exist!");
            return;
        }
        if (isLoading)
        {
            Debug.LogWarning("Already loading a scene!");
            return;
        }
        // Additive & Single load types
        StartCoroutine(LoadSceneAsyncEnumerator(sceneName,showUI, mode));
    }
    public void PerformAsyncOperation(AsyncOperation op, bool showUI = true)
    {
        if (isLoading)
        {
            Debug.LogWarning("Already performing an operation!");
            return;
        }
        StartCoroutine(PerformAsyncLoading(op, showUI));
    }
    #endregion


    // If scenes are loaded additively, this removes them.
    public void UnloadScene(string sceneName)
    {
        if (SceneManager.GetSceneByName(sceneName).isLoaded)
        {
            SceneManager.UnloadSceneAsync(sceneName);
        }
    }

    public void ReloadCurrentScene() => SceneManager.LoadScene(SceneManager.GetActiveScene().name);

    #region Helpers
    public void ShowUI()
    {
        if (loadingScreen != null) loadingScreen.SetActive(true);
        if (isSpawned) ShowUI_Observers(true);
    }

    public void HideUI()
    {
        if (loadingScreen != null) loadingScreen.SetActive(false);
        if (isSpawned) ShowUI_Observers(false);
    }

    // Why: hides only this machine's loading screen. Used after a network teardown, when the
    // observer RPC in HideUI can no longer be sent.
    public void HideUILocal()
    {
        if (loadingScreen != null) loadingScreen.SetActive(false);
    }

    public void SetProgress(float value)
    {
        if (progressBar != null) progressBar.value = value;
        if (isSpawned) SetProgress_Observers(value);
    }

    // Why: buffered, so a client that reconnects (SessionReconnectService keeps it in the scene) or
    // joins mid-session gets the last state. A client that was offline when the load ended missed
    // the hide, and the loading screen stayed over the game.
    [ObserversRpc(excludeSender: true, bufferLast: true)]
    private void ShowUI_Observers(bool show)
    {
        if (loadingScreen != null) loadingScreen.SetActive(show);
    }
    [ObserversRpc(excludeSender: true)]
    public void SetProgress_Observers(float value)
    {
        if (progressBar != null) progressBar.value = value;
    }

    #endregion


    private IEnumerator LoadSceneAsyncEnumerator(string sceneName, bool showUI) => PerformAsyncLoading(SceneManager.LoadSceneAsync(sceneName), showUI);
    private IEnumerator LoadSceneAsyncEnumerator(int sceneIndex, bool showUI, LoadSceneMode mode = LoadSceneMode.Single) => PerformAsyncLoading(SceneManager.LoadSceneAsync(sceneIndex, mode), showUI);
    private IEnumerator LoadSceneAsyncEnumerator(string sceneName, bool showUI, LoadSceneMode mode = LoadSceneMode.Single) => PerformAsyncLoading(SceneManager.LoadSceneAsync(sceneName, mode), showUI);
    private IEnumerator PerformAsyncLoading(AsyncOperation op, bool showLoadUI)
    {
        // Show loading UI if loading screen exists AND showLoadingScreen is checked
        if (showLoadUI) ShowUI();

        // Start loading scene in background but don't allow to switch yet
        async = op;
        async.allowSceneActivation = false;

        isLoading = true;

        // reset progress
        SetProgress(0f);
        currentFakeProgress = 0;

        //action start
        OnLoadStarted?.Invoke();

        while (!async.isDone)
        {
            if (useRealLoading)
            {
                // progress goes from 0 to 0.9 before activation
                float progress = Mathf.Clamp01(async.progress / 0.9f);
                SetProgress(progress);

                // action progress
                OnLoadProgress?.Invoke(progress);

                if (async.progress >= 0.9f)
                {
                    yield return new WaitForSeconds(0.5f); // small delay
                    async.allowSceneActivation = true; // switch scene
                }
                yield return null;
            }
            else
            {
                while (currentFakeProgress < 0.9f)
                {
                    float progress = Time.deltaTime * fakeLoadSpeed;
                    currentFakeProgress += progress;
                    SetProgress(currentFakeProgress);

                    if (!showRealProgressOnAction)
                    {
                        // action fake progress
                        OnLoadProgress?.Invoke(progress);
                    }

                    yield return new WaitForSeconds(.01f); //tiny delay
                }
                yield return new WaitForSeconds(fakeLoadTime);
                currentFakeProgress = 1f;
                SetProgress(1f);
                yield return new WaitForSeconds(0.5f); // small delay
                async.allowSceneActivation = true; // switch scene
            }
            yield return null;
        }
        isLoading = false;
        //action finished
        OnLoadFinished?.Invoke();
        HideUI();
    }
}