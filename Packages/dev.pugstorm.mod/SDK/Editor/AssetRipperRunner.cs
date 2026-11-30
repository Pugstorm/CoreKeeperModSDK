using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace PugMod
{
    internal static class AssetRipperRunner
    {
        private const string SERVER_ADDRESS_PREFIX = "Now listening on: ";

        public static async Task<string> ExportAssetsAsync(string gamePath, ImporterSettings settings)
        {
            if (Application.platform != RuntimePlatform.WindowsEditor && Application.platform != RuntimePlatform.LinuxEditor)
            {
                throw new InvalidOperationException("Automatic asset extraction supports Windows and Linux editors.");
            }

            bool isLinux = Application.platform == RuntimePlatform.LinuxEditor;
            string executableExtension = isLinux ? "" : ".exe";

            if (string.IsNullOrEmpty(gamePath) || (!File.Exists(Path.Combine(gamePath, "CoreKeeper" + executableExtension)) && !File.Exists(Path.Combine(gamePath, "CoreKeeperServer" + executableExtension))))
            {
                throw new DirectoryNotFoundException("Select the built Core Keeper game folder in Install Path first.");
            }

            string workingDirectory = Path.GetFullPath("Library/PugMod/AssetRipper");
            string progressMessage = "Preparing AssetRipper...";
            using var cancellationTokenSource = new CancellationTokenSource();

            void UpdateProgress()
            {
                if (EditorUtility.DisplayCancelableProgressBar("Update Game Assets", progressMessage, 0.5f))
                {
                    cancellationTokenSource.Cancel();
                }
            }

            EditorApplication.LockReloadAssemblies();
            EditorApplication.update += UpdateProgress;
            EditorApplication.quitting += cancellationTokenSource.Cancel;

            try
            {
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath("Packages/dev.pugstorm.assetripper/package.json");


                string platform = isLinux ? "linux-x64" : "win-x64";
                string archivePath = Path.Combine(package.resolvedPath, "Tools~", isLinux ? "AssetRipper_linux_x64.zip" : "AssetRipper_win_x64.zip");
                string toolDirectory = Path.Combine(workingDirectory, package.version, platform);

                progressMessage = "Preparing AssetRipper 1.2.1...";
                await ExtractToolAsync(archivePath, toolDirectory, cancellationTokenSource.Token);

                string executablePath = Path.Combine(toolDirectory, "AssetRipper.GUI.Free" + executableExtension);

                var exportPath = await RunAsync(executablePath, Path.GetFullPath(gamePath), workingDirectory, message => progressMessage = message, cancellationTokenSource.Token);

                cancellationTokenSource.Token.ThrowIfCancellationRequested();
                ValidateExport(exportPath, settings);

                return exportPath;
            }
            catch (OperationCanceledException) when (cancellationTokenSource.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"{ex.Message}\n\nLog: {Path.Combine(workingDirectory, "AssetRipper.log")}", ex);
            }
            finally
            {
                EditorApplication.update -= UpdateProgress;
                EditorApplication.quitting -= cancellationTokenSource.Cancel;
                EditorUtility.ClearProgressBar();
                EditorApplication.UnlockReloadAssemblies();
            }
        }

        internal static async Task ExtractToolAsync(string archivePath, string toolDirectory, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (Directory.Exists(toolDirectory))
            {
                return;
            }

            string temporaryDirectory = toolDirectory + ".tmp";

            try
            {
                if (Directory.Exists(temporaryDirectory))
                {
                    Directory.Delete(temporaryDirectory, true);
                }

                await Task.Run(() => ZipFile.ExtractToDirectory(archivePath, temporaryDirectory), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Directory.Move(temporaryDirectory, toolDirectory);
            }
            finally
            {
                if (Directory.Exists(temporaryDirectory))
                {
                    Directory.Delete(temporaryDirectory, true);
                }
            }
        }

        internal static async Task<string> RunAsync(string executablePath, string gamePath, string workingDirectory, Action<string> reportProgress, CancellationToken cancellationToken)
        {
            string assetRipperDirectory = Path.GetDirectoryName(executablePath);
            string exportDirectory = Path.Combine(workingDirectory, "Export");
            string logPath = Path.Combine(workingDirectory, "AssetRipper.log");

            string exportDirectoryPrefix = Path.GetFullPath(exportDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string gameDirectoryPrefix = Path.GetFullPath(gamePath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

            if (exportDirectoryPrefix.StartsWith(gameDirectoryPrefix, StringComparison.OrdinalIgnoreCase) || gameDirectoryPrefix.StartsWith(exportDirectoryPrefix, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The extraction cache must be separate from the game folder.");
            }

            if (Directory.Exists(exportDirectory))
            {
                Directory.Delete(exportDirectory, true);
            }

            Directory.CreateDirectory(exportDirectory);

            if (Application.platform == RuntimePlatform.LinuxEditor)
            {
                // Package installation or copying from Windows can lose the executable permission.
                var chmodStartInfo = new ProcessStartInfo("/bin/chmod") { UseShellExecute = false, CreateNoWindow = true };
                chmodStartInfo.ArgumentList.Add("u+x");
                chmodStartInfo.ArgumentList.Add(executablePath);
                using var chmodProcess = Process.Start(chmodStartInfo);
                chmodProcess.WaitForExit();
            }

            File.Delete(Path.Combine(assetRipperDirectory, "AssetRipper.Settings.json"));
            File.Delete(logPath);

            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(executablePath)
                {
                    Arguments = $"--launch-browser false --port 0 --log-path \"{logPath}\"",
                    WorkingDirectory = workingDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                }
            };

            reportProgress("Starting AssetRipper 1.2.1...");
            cancellationToken.ThrowIfCancellationRequested();
            process.Start();
            Task outputReadTask = Task.CompletedTask;

            try
            {
                using var cancellationRegistration = cancellationToken.Register(StopProcess);
                string serverAddress = null;

                using (var startupTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(1)))
                using (startupTimeout.Token.Register(StopProcess))
                {
                    string outputLine;

                    while ((outputLine = await process.StandardOutput.ReadLineAsync()) != null)
                    {
                        outputLine = outputLine.Trim();

                        if (outputLine.StartsWith(SERVER_ADDRESS_PREFIX, StringComparison.Ordinal))
                        {
                            serverAddress = outputLine.Substring(SERVER_ADDRESS_PREFIX.Length);
                            break;
                        }
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (serverAddress == null)
                {
                    throw new InvalidOperationException("AssetRipper did not start within one minute or exited.");
                }

                outputReadTask = process.StandardOutput.ReadToEndAsync();

                using var httpHandler = new HttpClientHandler
                {
                    AllowAutoRedirect = false,
                    UseProxy = false
                };

                using var httpClient = new HttpClient(httpHandler)
                {
                    BaseAddress = new Uri(serverAddress),
                    Timeout = TimeSpan.FromHours(2)
                };

                reportProgress("Reading Core Keeper assets. This can take several minutes...");
                await SendCommandAsync(httpClient, "/LoadFolder", gamePath, cancellationToken);
                VerifyCommandCompleted(logPath, "Processing : Finished processing assets");

                reportProgress("Exporting Core Keeper assets. This can take several minutes...");
                await SendCommandAsync(httpClient, "/Export/UnityProject", exportDirectory, cancellationToken);
                VerifyCommandCompleted(logPath, "Export : Finished post-export");

                return exportDirectory;
            }
            finally
            {
                StopProcess();
                process.WaitForExit();
                await outputReadTask;
            }

            // Also runs when Unity quits, before async continuations can stop running.
            void StopProcess()
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                    }
                }
                catch (InvalidOperationException)
                {
                    // The process has already exited.
                }
            }
        }

        private static void ValidateExport(string exportPath, ImporterSettings settings)
        {
            var requiredPaths = new FileSystemInfo[]
            {
                new DirectoryInfo(Path.Combine(exportPath, settings.assetRipperDataPath)),
                new DirectoryInfo(Path.Combine(exportPath, settings.assetRipperPrefabsPath)),
                new DirectoryInfo(Path.Combine(exportPath, settings.assetRipperMonoBehaviourPath)),
                new DirectoryInfo(Path.Combine(exportPath, settings.assetRipperTexture2DPath)),
                new FileInfo(Path.Combine(exportPath, settings.assetRipperAddressablesCatalogPath)),
                new FileInfo(Path.Combine(exportPath, settings.assetRipperResourcesPath, "I2Languages.asset")),
                new FileInfo(Path.Combine(exportPath, settings.assetRipperResourcesPath, "I2Languages.asset.meta")),
                new FileInfo(Path.Combine(exportPath, settings.assetRipperAssembliesPath, "PugSprite.dll.meta")),
                new FileInfo(Path.Combine(exportPath, settings.assetRipperAssembliesPath, "ScriptableData.dll.meta"))
            };

            foreach (var requiredPath in requiredPaths)
            {
                if (!requiredPath.Exists)
                {
                    throw new FileNotFoundException($"AssetRipper export is missing {requiredPath.FullName}");
                }
            }
        }

        private static void VerifyCommandCompleted(string logPath, string completionMessage)
        {
            // 1.2.1 also redirects on exceptions, so HTTP 302 alone is not success.

            if (!File.Exists(logPath) || !File.ReadLines(logPath).Contains(completionMessage))
            {
                throw new InvalidOperationException("AssetRipper did not finish successfully.");
            }
        }

        private static async Task SendCommandAsync(HttpClient httpClient, string command, string path, CancellationToken cancellationToken)
        {
            using var formContent = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("Path", path)
            });

            using var response = await httpClient.PostAsync(command, formContent, cancellationToken);
        }
    }
}
