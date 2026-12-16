using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using static UnityEngine.Rendering.GPUSort;

/// <summary>
/// Nestoras
/// 
/// A surface for logs and exceptions to appear inside the build.
/// Has some internal commands and allows other scripts to subscribe to them, or register their own
/// </summary>
public class DevConsole : MonoBehaviour
{
    #region Declarations
    #region UI
    [Header("UI")]
    private GameObject root;
    private GameObject screen;
    private HorizontalOrVerticalLayoutGroup screenLayoutGroup;
    [SerializeField] private GameObject logPrefab;
    private ScrollRect logsScrollRect;
    private Transform logsContent;
    private GameObject stackTracePanel;
    private TMP_InputField stackTraceInputField;
    private RectTransform stackTraceContentTransform;
    private RectTransform stackTraceTransform;
    private TMP_InputField commandLine;
    private LogTypeToggle logsToggle;
    private LogTypeToggle warningsToggle;
    private LogTypeToggle errorsToggle;
    private Dictionary<LogType, AudioSource> notifications = new Dictionary<LogType, AudioSource>();
    #endregion

    #region Input
    [Header("Input")]
    private InputAction submitAction;
    private InputAction scrollAction;
    #endregion

    #region Settings
    [Header("Settings")]
    [Tooltip("How many logs to keep in the console at once. -1 = Infinite")] [Min(-1)]
    [SerializeField] private int maxLogs = -1;
    [Tooltip("How many commands to keep in history. -1 = Infinite")] [Min(-1)]
    [SerializeField] private int historyDepth = 50;
    #endregion

    #region Events
    [Header("Events")] [Space(5)]
    public UnityEvent onConsoleToggledOn;
    public UnityEvent onConsoleToggledOff;
    public UnityEvent<LogEntry> onLogReceived;
    public static Action<string[]> onCommandEntered;
    #endregion

    #region Structures
    [Header("Structures")]
    public static DevConsole instance;
    private readonly Queue<GameObject> logObjects = new Queue<GameObject>();
    private readonly Queue<LogEntry> logs = new Queue<LogEntry>();
    [Serializable]
    public class LogEntry
    {
        public string message;
        public string stackTrace;
        public LogType type;
        
        public DateTime timestamp;
        public TextMeshProUGUI textComponent;
        public bool isCommand;
        public Image background;

        public LogEntry(string message = null, string stackTrace = null, LogType type = default)
        {
            this.message = message;
            this.stackTrace = stackTrace;
            this.type = type;

            timestamp = DateTime.Now;
        }

        public string Format(bool includeStackTrace = true, bool includeTimestamp = false)
        {
            StringBuilder sb = new StringBuilder();
            if (includeTimestamp) sb.Append($"[{timestamp}] ");
            sb.Append($"[{type}] {message}");

            if (includeStackTrace && !string.IsNullOrWhiteSpace(stackTrace))
            {
                sb.AppendLine();
                sb.Append(stackTrace.TrimEnd('\n'));
            }
            return sb.ToString();
        }
    }

    public static Dictionary<string, CommandData> commands { get; } = new Dictionary<string, CommandData>();
    [Serializable]
    public class CommandData
    {
        public string description { get; }
        public Action<string[]> callback;
        public string manual { get; }

        /// <param name="description">Appears in help list</param>
        /// <param name="callback">Called when executing the command from the console</param>
        /// <param name="manual">Extra info about the command. Appears when executing "help <commandName>"</param>
        public CommandData(string description, Action<string[]> callback, string manual = null)
        {
            this.description = description;
            this.callback = callback;
            this.manual = manual;
        }

        public void Execute(string[] args) => callback?.Invoke(args);
    }
    #endregion

    #region Multi-threaded logging
    [Header("Multi-threaded logging")]
    private static int mainThreadId;
    private static readonly Queue<LogEntry> mainThreadLogQueue = new();
    private static readonly object queueLock = new();
    private static class UnityMainThreadDispatcher
    {
        public static bool IsMainThread => System.Threading.Thread.CurrentThread.ManagedThreadId == mainThreadId;
    }
    #endregion

    #region Console State
    [Header("Console State")]
    public bool isOpen { get; private set; }
    private static bool logCommands = true; // echo
    // Why: a UI row per log costs CPU and memory, and in release builds the console cannot be
    // opened (C4). There, logs go to Player.log and Console.log only.
    private static bool showLogsInUI;
    private bool screenIsVertical;
    private bool showLogs = true;
    private bool showWarnings = true;
    private bool showErrors = true;
    private int historyIndex = -1;
    private List<string> commandHistory = new List<string>();
    public static Dictionary<LogType, Sprite> icons = new Dictionary<LogType, Sprite>();
    private LogEntry focusedEntry;
    #endregion
    #endregion

    #region Init
    private void Awake()
    {
        if (instance == null) instance = this;
        else
        {
            Destroy(gameObject);
            return;
        }
        // Why: see showLogsInUI.
        showLogsInUI = Debug.isDebugBuild;

        // Set up UI references
        root = transform.GetChild(0).gameObject;
        screen = root.transform.GetChild(0).gameObject;
        screen.TryGetComponent(out screenLayoutGroup);
        commandLine = root.transform.GetChild(1).GetComponentInChildren<TMP_InputField>(true);
        screen.transform.GetChild(0).TryGetComponent(out logsScrollRect);
        logsContent = logsScrollRect.content;
        stackTracePanel = screen.transform.GetChild(1).gameObject;
        stackTraceInputField = stackTracePanel.GetComponentInChildren<TMP_InputField>(true);
        foreach (LogTypeToggle toggleButton in root.GetComponentsInChildren<LogTypeToggle>(true))
        {
            switch (toggleButton.type)
            {
                case LogType.Log:
                    logsToggle = toggleButton;
                    break;
                case LogType.Warning:
                    warningsToggle = toggleButton; break;
                case LogType.Error:
                case LogType.Exception:
                case LogType.Assert:
                    errorsToggle = toggleButton;
                    break;
            }
        }

        RegisterCommand("cls", new CommandData("Clears the screen.", ClearScreen));

        screenIsVertical = screenLayoutGroup is VerticalLayoutGroup;
        stackTraceContentTransform = (RectTransform)stackTraceInputField.transform.parent;
        stackTraceTransform = (RectTransform)stackTraceInputField.transform;
        // Enforce text wrapping for stack trace input field
        stackTraceInputField.textComponent.textWrappingMode = TextWrappingModes.Normal;

        // Instance specific assignments
        mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;

        // Input
        submitAction = InputBridge.Actions.DevConsole.Submit;
        scrollAction = InputBridge.Actions.DevConsole.ScrollHistory;
        submitAction.performed += OnSubmit;
        scrollAction.performed += OnScrollHistory;
        InputBridge.OnContextChanged += OnToggleConsole;
        onCommandEntered += TryRunningAsBuiltInCommand;

        // Notifications
        foreach (AudioSource notification in transform.GetComponentsInChildren<AudioSource>(true))
        {
            if (notification.clip.name.Equals("log_alert", StringComparison.OrdinalIgnoreCase)) notifications[LogType.Log] = notification;
            else if (notification.clip.name.Equals("warning_alert", StringComparison.OrdinalIgnoreCase)) notifications[LogType.Warning] = notification;
            else if (notification.clip.name.Equals("error_alert", StringComparison.OrdinalIgnoreCase))
            {
                notifications[LogType.Error] = notification;
                notifications[LogType.Exception] = notification;
                notifications[LogType.Assert] = notification;
            }
        }
        onLogReceived.AddListener(entry =>
        {
            if (!isOpen && notifications.TryGetValue(entry.type, out AudioSource notification))
            {
                // Only play once
                bool shouldPlaySound = !notification.gameObject.activeInHierarchy;
                notification.gameObject.SetActive(true);
                if (shouldPlaySound) notification.Play();
            }
        });
        onConsoleToggledOn.AddListener(() =>
        {
            foreach (AudioSource notification in notifications.Values) notification.gameObject.SetActive(false);
        });
    }
    private void OnDestroy()
    {
        if (instance == this)
        {
            if (TryGetCommand("cls", out CommandData commandData)) commands.Remove("cls");
            instance = null;
        }
        if (submitAction != null) submitAction.performed -= OnSubmit;
        if (scrollAction != null) scrollAction.performed -= OnScrollHistory;
        InputBridge.OnContextChanged -= OnToggleConsole;
        onCommandEntered -= TryRunningAsBuiltInCommand;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
    private static void FetchIcons()
    {
        try
        {
            icons.Add(LogType.Log, Resources.Load<Sprite>("DevConsole/log"));
            icons.Add(LogType.Warning, Resources.Load<Sprite>("DevConsole/warning"));
            Sprite error = Resources.Load<Sprite>("DevConsole/error");
            icons.Add(LogType.Error, error);
            icons.Add(LogType.Exception, error);
            icons.Add(LogType.Assert, error);
        }
        catch { }
    }

    // Register some basic internal commands
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
    private static void InternalCommands()
    {
        RegisterCommand("exit", new CommandData("Closes the game.", args =>
        {
            Application.Quit();
#if UNITY_EDITOR
            UnityEditor.EditorApplication.ExitPlaymode();
#endif
        }, "Will also exit playmode in the editor."));
        RegisterCommand("help", new CommandData("Shows this list. Gives extra info about specific commands.", args =>
        {
            StringBuilder sb = new StringBuilder();

            // Show all commands
            if (args.Length < 1)
            {
                sb.AppendLine("<b>Available Commands:</b>");
                foreach (KeyValuePair<string, CommandData> entry in commands.OrderBy(c => c.Key)) sb.AppendLine($"<color=#00FFFF>{entry.Key}</color><pos=10em>: {entry.Value.description}");

                Debug.Log(sb.ToString());
                return;
            }
            if (TryGetCommand(args[0], out CommandData command))
            {
                sb.AppendLine($"<b><color=#00FFFF>{args[0].ToLower()}</color></b>");
                sb.AppendLine(command.description);
                if (!string.IsNullOrEmpty(command.manual)) sb.AppendLine(command.manual);

                Debug.Log(sb.ToString());
            }
            else Debug.LogWarning($"Unknown command: {args[0]}");
        }));
        RegisterCommand("echo", new CommandData("Log a string.", args =>
        {
            if (args.Length < 1)
            {
                Debug.Log($"ECHO is {(logCommands ? "on" : "off")}.");
                return;
            }
            switch (args[0].ToLower())
            {
                case "on":
                    logCommands = true;
                    break;
                case "off":
                    logCommands = false;
                    break;
                default:
                    Debug.Log(args[0]);
                    break;
            }
        }, "Passing <color=green>on</color>/<color=green>off</color> as arguments toggles automatic command logging. You may use '@' before your command to suppress the echo."));
#if DEVELOPMENT_BUILD || UNITY_EDITOR
        RegisterCommand("exception", new CommandData("Causes an exception.", args =>
        {
            switch (args[0])
            {
                case "null":
                    object obj = null;
                    obj.ToString();
                    break;

                case "divide0":
                    int x = 0;
                    int y = 10 / x;
                    break;

                case "tasksetup":
                    Task.Run(() => throw new Exception("Task exception!"));
                    break;

                case "taskflush":
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    break;

                case "stack":
                    StackOverflow();
                    break;

                case "crash":
                    Environment.FailFast("Forced crash via command");
                    break;

                default:
                    throw new Exception("Test exception (Unity handled)");
            }
        }, "Arguments: <color=green>null</color> causes a null reference exception.\n<color=green>divide0</color> causes a devide by zero exception.\n<color=green>tasksetup</color> throws an unobserved exception on a new thread.\nUse <color=green>taskflush</color> to force garbage collection.\n<color=green>stack</color> causes a stack overflow.\n<color=green>crash</color> crashes the running process."));
#endif
    }
    private static void StackOverflow() => StackOverflow();
    private void ClearScreen(string[] args)
    {
        while (logObjects.Count > 0) Destroy(logObjects.Dequeue());
        logs.Clear();
        if (focusedEntry != null) OnEntryClicked(focusedEntry);
    }
    #endregion

    #region Navigation
    private void OnToggleConsole(InputBridge.InputContext context)
    {
        isOpen = context == InputBridge.InputContext.DevConsole;
        root.SetActive(isOpen);
        
        if (isOpen)
        {
            onConsoleToggledOn?.Invoke();
            commandLine.ActivateInputField();
            // Scroll to bottom only if we were previously near the top or bottom
            if (Mathf.Pow(logsScrollRect.verticalNormalizedPosition * 2 - 1, 2) >= 0.95f) StartCoroutine(nameof(ScrollToBottomNextFrame));
        }
        else onConsoleToggledOff?.Invoke();
    }

    private void OnSubmit(InputAction.CallbackContext context)
    {
        string input = commandLine.text.Trim();
        if (string.IsNullOrWhiteSpace(input)) return;

        commandHistory.Add(input);
        // Clear first commands to avoid going over the limit
        if (historyDepth >= 0 && commandHistory.Count -1 >= historyDepth) commandHistory.RemoveAt(0);
        historyIndex = commandHistory.Count;

        if (logCommands && input[0] != '@') LogToUI(new LogEntry($"> {input}", "", LogType.Log), true); // Suppress echo optionally

        commandLine.text = "";
        commandLine.ActivateInputField();

        string[] args = ParseArguments(input);
        onCommandEntered?.Invoke(args);        
    }
    private string[] ParseArguments(string input)
    {
        List<string> args = new List<string>();

        bool inQuotes = false;
        System.Text.StringBuilder current = new System.Text.StringBuilder();

        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];

            if (c == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (c == '\\' && i + 1 < input.Length && input[i + 1] == '"')
            {
                current.Append('"');
                i++; // skip next char
                continue;
            }

            // Split on spaces ONLY if not inside quotes
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }
            }
            else current.Append(c);
        }

        // Add last argument
        if (current.Length > 0) args.Add(current.ToString());

        return args.ToArray();
    }

    private void OnScrollHistory(InputAction.CallbackContext context)
    {
        float value = context.ReadValue<float>();

        if (Mathf.Approximately(value, 0)) return;

        if (commandHistory.Count == 0) return;

        historyIndex += value > 0 ? -1 : 1;
        historyIndex = Mathf.Clamp(historyIndex, 0, commandHistory.Count);

        commandLine.SetTextWithoutNotify(historyIndex == commandHistory.Count ? "" : commandHistory[historyIndex]);
        StartCoroutine(nameof(SetCaretToEndNextFrame));
    }
    private IEnumerator SetCaretToEndNextFrame()
    {
        yield return null;

        commandLine.ActivateInputField();
        commandLine.ForceLabelUpdate();

        int pos = commandLine.text.Length;
        commandLine.caretPosition = pos;
        commandLine.selectionAnchorPosition = pos;
        commandLine.selectionFocusPosition = pos;
    }
    #endregion

    #region Toggling
    public void RotateScreenLayout()
    {
        screenIsVertical = !screenIsVertical;
        DestroyImmediate(screenLayoutGroup);
        if (screenIsVertical) screenLayoutGroup = screen.AddComponent<VerticalLayoutGroup>();
        else screenLayoutGroup = screen.AddComponent<HorizontalLayoutGroup>();
        screenLayoutGroup.childControlWidth = true;
        screenLayoutGroup.childControlHeight = true;
    }
    public void ToggleLogs()
    {
        showLogs = !showLogs;
        logsToggle.Toggle(showLogs);
        RefreshLogVisibility();
    }
    public void ToggleWarnings()
    {
        showWarnings = !showWarnings;
        warningsToggle.Toggle(showWarnings);
        RefreshLogVisibility();
    }
    public void ToggleError()
    {
        showErrors = !showErrors;
        errorsToggle.Toggle(showErrors);
        RefreshLogVisibility();
    }
    private bool ShouldShow(LogEntry entry) => entry.isCommand || entry.type switch
    {
        LogType.Log => showLogs,
        LogType.Warning => showWarnings,
        LogType.Error => showErrors,
        LogType.Exception => showErrors,
        LogType.Assert => showErrors,
        _ => true
    };
    private void RefreshLogVisibility()
    {
        foreach (LogEntry entry in logs)
        {
            if (entry.textComponent != null) entry.textComponent.gameObject.SetActive(ShouldShow(entry));
        }
        if (focusedEntry != null && !ShouldShow(focusedEntry)) OnEntryClicked(focusedEntry);
    }
    #endregion

    #region Logging
    public static void Log(LogEntry entry, bool isCommand = false)
    {
        // Why: no UI rows, and so no notification sound, in release builds (see showLogsInUI).
        if (instance == null || !showLogsInUI) return;

        // Log instantly if on main thread, otherwise enqueue for next update
        if (UnityMainThreadDispatcher.IsMainThread) instance.LogToUI(entry, isCommand);
        else lock (queueLock) mainThreadLogQueue.Enqueue(entry);
    }
    private void Update()
    {
        // Process any queued log entries from other threads
        while (true)
        {
            LogEntry entry = null;
            lock (queueLock)
            {
                if (mainThreadLogQueue.Count > 0) entry = mainThreadLogQueue.Dequeue();
                else break;
            }

            if (entry != null) LogToUI(entry);
        }

        // Manualy update scroll rect content height so that it works with the input field
        stackTraceContentTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, stackTraceTransform.rect.height + 10);
    }
    private void LogToUI(LogEntry entry, bool isCommand = false)
    {
        if (entry.message == null || entry.stackTrace == null) return;

        // Enforce max logs and reuse oldest log GameObject
        GameObject log = null;
        if (maxLogs >= 0 && logs.Count >= maxLogs)
        {
            logs.Dequeue();
            log = logObjects.Dequeue();
            log.transform.SetAsLastSibling();
        }
        else log = Instantiate(logPrefab, logsContent);

        entry.textComponent = log.GetComponent<TextMeshProUGUI>();
        AdvancedButton button = log.GetComponent<AdvancedButton>();
        Image icon = log.GetComponentsInChildren<Image>(true).First();
        entry.background = log.GetComponentsInChildren<Image>(true).Last();
        entry.isCommand = isCommand;

        if (entry.isCommand)
        {
            // Hide icon
            icon.gameObject.SetActive(false);
            entry.textComponent.text = entry.message;
        }
        else
        {
            // Assign correct icon and append the first line of the stack trace
            icon.sprite = icons[entry.type];
            string stackPreview = entry.stackTrace?.Split('\n').Skip(1).FirstOrDefault() ?? entry.stackTrace ?? "";
            entry.textComponent.text = $"<line-indent=1.5em>{entry.message}</line-indent><size=0.8em>\n{stackPreview}</size>";
        }

        // Why: a reused row kept the listeners of every entry it showed before, so a right click
        // copied all of them and the old entries stayed in memory. Clear them first.
        button.OnRightClick.RemoveAllListeners();
        button.OnLeftClick.RemoveAllListeners();
        // Copy on right click
        button.OnRightClick.AddListener(() => GUIUtility.systemCopyBuffer = entry.Format(true, true));
        // Show stack trace on left click
        if (!entry.isCommand) button.OnLeftClick.AddListener(() => OnEntryClicked(entry));

        logs.Enqueue(entry);
        logObjects.Enqueue(log);

        // Scroll to bottom if already near the bottom
        if (logsScrollRect.verticalNormalizedPosition <= 0.05f) StartCoroutine(nameof(ScrollToBottomNextFrame));
        
        log.SetActive(ShouldShow(entry));
        onLogReceived?.Invoke(entry);
    }
    private void OnEntryClicked(LogEntry entry)
    {
        if (entry.background == null) return;

        // Remove color from last focused entry
        Color color = entry.background.color;
        color.a = 0;
        if (focusedEntry?.background != null) focusedEntry.background.color = color;

        if (focusedEntry == entry)
        {
            focusedEntry = null;
            stackTracePanel.SetActive(false);
        }
        else
        {
            focusedEntry = entry;
            stackTracePanel.SetActive(true);
            stackTraceInputField.text = entry.Format(true, true);
            color.a = 0.2f;
            entry.background.color = color;
        }
    }
    private IEnumerator ScrollToBottomNextFrame()
    {
        yield return null;
        Canvas.ForceUpdateCanvases();
        logsScrollRect.verticalNormalizedPosition = 0f;
    }
    #endregion

    #region Commands API
    public static void RegisterCommand(string name, CommandData commandData) => commands.TryAdd(name, commandData);
    public static bool TryGetCommand(string name, out CommandData commandData) => commands.TryGetValue(name.ToLower(), out commandData);
    private void TryRunningAsBuiltInCommand(string[] args)
    {
        if (args.Length == 0) return;

        string commandName = args[0].TrimStart('@').ToLower();
        string[] commandArgs = args.Length > 1 ? args[1..] : Array.Empty<string>();

        if (TryGetCommand(commandName, out CommandData commandData)) commandData.Execute(commandArgs);
        else Debug.LogWarning($"Unknown command: {commandName}");
    }
    #endregion
}
