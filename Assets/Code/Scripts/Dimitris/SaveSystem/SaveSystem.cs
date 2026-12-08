using Newtonsoft.Json;
using System;
using System.IO;
using System.Linq;
using UnityEngine;

public static class SaveSystem
{
    //Define a fixed safe path that points to the folder where the game saves are
    public static readonly string SAVE_FOLDER = Application.persistentDataPath + "/Saves";
    public static readonly string SAVE_PREFIX = "SaveFile_";
    public static event Action<SaveData> OnSaveEvent, OnLoadEvent;
    static SaveSystem() => Init();

    public static void Init()
    {
        //Testing if folder of saves already exists and if not creating folder
        if (!Directory.Exists(SAVE_FOLDER))
        {
            Directory.CreateDirectory(SAVE_FOLDER);
        }
    }

    // Christina: Save is also called from a background thread (CollectibleInteractable uses
    // Task.Run). The lock stops two saves from writing the same temp file at once.
    private static readonly object saveLock = new object();

    public static void Save(SaveData data, int slotIndex)
    {
        try
        {
            string slotName = GetFileName(slotIndex);
            string path = Path.Combine(SAVE_FOLDER, slotName);
            string tempPath = path + ".tmp";
            string json = JsonConvert.SerializeObject(data);

            lock (saveLock)
            {
                // Christina: write the new save to a temp file first. A crash or power cut during
                // the write then damages only the temp file, never the real save.
                using (FileStream stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (StreamWriter writer = new StreamWriter(stream))
                {
                    writer.Write(json);
                    writer.Flush();
                    // Christina: push the bytes to the disk before the swap below, so the temp
                    // file is complete even if Windows crashes right after.
                    stream.Flush(true);
                }

                if (File.Exists(path))
                {
                    // Christina: File.Replace swaps the files in one step and keeps the previous
                    // save as .bak, so a complete save is always on disk to fall back to.
                    File.Replace(tempPath, path, path + ".bak");
                }
                else
                {
                    // Christina: File.Replace needs an existing target. The first save of a slot is a move.
                    File.Move(tempPath, path);
                }
            }

            Debug.Log("Saved: " + slotName);
            OnSaveEvent?.Invoke(data);
        }
        catch (Exception e)
        {
            Debug.LogError("Failed to save: " + e.Message);
        }
    }

    public static void QuickSave(SaveData data) => Save(data, slotIndex: 100);
    
    public static SaveData Load(int slotIndex)
    {
        string path = Path.Combine(SAVE_FOLDER, GetFileName(slotIndex));

        // Christina: if the save is damaged (half-written JSON), the backup from the previous
        // save is usually fine. Losing one save is better than losing all progress.
        SaveData data = TryRead(path) ?? TryRead(path + ".bak");

        if (data == null)
        {
            Debug.LogWarning("No valid save in slot " + slotIndex);
            return null;
        }

        OnLoadEvent?.Invoke(data);
        return data;
    }
    
    // Christina: one place that reads and parses a save file. Any IO or JSON error returns null
    // instead of throwing, so the caller can fall back to the backup.
    private static SaveData TryRead(string path)
    {
        if (!File.Exists(path)) return null;

        try
        {
            return JsonConvert.DeserializeObject<SaveData>(File.ReadAllText(path));
        }
        catch (Exception e)
        {
            Debug.LogWarning($"Could not read save '{Path.GetFileName(path)}': {e.Message}");
            return null;
        }
    }

    public static SaveData LoadLast()
    {
        try
        {
            FileInfo[] saveFiles = new DirectoryInfo(SAVE_FOLDER).GetFiles("*.txt");

            // Christina: newest first. If the newest save and its backup are both damaged,
            // the next newest file is tried instead of failing on the first bad one.
            foreach (FileInfo file in saveFiles.OrderByDescending(f => f.LastWriteTimeUtc))
            {
                SaveData data = TryRead(file.FullName) ?? TryRead(file.FullName + ".bak");
                if (data == null) continue;

                Debug.Log("Loaded:" + file.Name);
                OnLoadEvent?.Invoke(data);
                return data;
            }
        }
        catch (Exception e)
        {
            // Christina: LoadLast runs at startup (RefrenceManager, AfterAssembliesLoaded). An
            // exception here used to leave CurrentSave null and break every launch.
            Debug.LogError("LoadLast failed: " + e.Message);
        }

        Debug.Log("No valid save files found, starting a new save");
        return new SaveData();
    }
    
    public static void DeleteSave(int slotIndex)
    {
        string filePath = Path.Combine(SAVE_FOLDER, GetFileName(slotIndex));

        // Christina: delete the backup and any leftover temp file too. Otherwise Load would
        // fall back to the .bak and bring the deleted save back.
        File.Delete(filePath + ".bak");
        File.Delete(filePath + ".tmp");

        if (File.Exists(filePath))
        {
            File.Delete(filePath);
            Debug.Log($"Deleted save at slot {slotIndex}");
            return;
        }

        Debug.Log($"Save at slot {slotIndex} not found.");
    }

    public static void DeleteAllSaves()
    {
        if (Directory.Exists(SAVE_FOLDER))
        {
            DirectoryInfo direct = new DirectoryInfo(SAVE_FOLDER);

            // Christina: the .bak and .tmp files hold saves too. Leaving them would let
            // Load restore progress the player chose to delete.
            foreach (FileInfo file in direct.GetFiles("*.txt")
                         .Concat(direct.GetFiles("*.bak"))
                         .Concat(direct.GetFiles("*.tmp")))
            {
                file.Delete();
            }
            Debug.Log("All saves have been deleted!");
        }
    }
    
    static string GetFileName(int slotIndex) => $"{SAVE_PREFIX}{slotIndex}.txt";
    
    public static bool SaveExists(int slotIndex)
    {
        string path = Path.Combine(SAVE_FOLDER, GetFileName(slotIndex));
        return File.Exists(path);
    }
}
