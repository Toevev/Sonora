using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sonora.Controls;
using Sonora.Converters;
using Sonora.Helpers;
using Sonora.Models;
using Sonora.Services;
using Sonora.ViewModels;
using Wpf.Ui.Appearance;

namespace Sonora.Diagnostics;

/// <summary>
/// 无界面自检（<c>Sonora.exe --selftest</c>）：
/// 覆盖配置往返 / 损坏回退、低音量检测算法的持续与迟滞行为、
/// 麦克风枚举与实时 dB 采样、以及两个窗口的 XAML 加载与音量条绘制。
/// </summary>
public static class SelfTest
{
    public static int Run(string logPath)
    {
        var report = new StringBuilder();
        var failures = 0;
        var skipped = 0;

        void Pass(string name, string? detail = null)
            => report.AppendLine($"[PASS] {name}{(detail is null ? string.Empty : " :: " + detail)}");

        void Fail(string name, string? detail = null)
        {
            failures++;
            report.AppendLine($"[FAIL] {name}{(detail is null ? string.Empty : " :: " + detail)}");
        }

        void Skip(string name, string? detail = null)
        {
            skipped++;
            report.AppendLine($"[SKIP] {name}{(detail is null ? string.Empty : " :: " + detail)}");
        }

        void Check(string name, bool condition, string? detail = null)
        {
            if (condition)
            {
                Pass(name, detail);
            }
            else
            {
                Fail(name, detail);
            }
        }

        report.AppendLine($"Sonora selftest @ {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        report.AppendLine($"BaseDirectory : {AppContext.BaseDirectory}");
        report.AppendLine($"OS            : {Environment.OSVersion}");
        report.AppendLine($"Runtime       : {Environment.Version}");
        report.AppendLine();

        // ---------------------------------------------------------------
        // 0. 应用元信息（版本 / 作者与 csproj 同步）
        // ---------------------------------------------------------------
        report.AppendLine("== 应用元信息 ==");
        Check("产品名为 Sonora", AppMetadata.ProductName == "Sonora", AppMetadata.ProductName);
        Check("完整显示名为 Sonora • 朗声", AppMetadata.ProductDisplayName == "Sonora • 朗声", AppMetadata.ProductDisplayName);
        Check("开发者为 Samiko", AppMetadata.Developer == "Samiko", AppMetadata.Developer);
        Check("纯版本号为 26.12.3 且已剥离 + 后缀", AppMetadata.DisplayVersion == "26.12.3" && !AppMetadata.DisplayVersion.Contains('+'), AppMetadata.FullVersion);
        Check("完整版本前缀与纯版本号一致", AppMetadata.FullVersion.StartsWith(AppMetadata.DisplayVersion, StringComparison.Ordinal), AppMetadata.FullVersion);
        Check("GitHub Releases 地址正确", AppMetadata.ReleasesUrl == "https://github.com/Toevev/Sonora/releases", AppMetadata.ReleasesUrl);
        Check(
            "环境复制文本包含完整版本号",
            AppMetadata.BuildEnvironmentInfo().Contains(AppMetadata.FullVersion, StringComparison.Ordinal),
            AppMetadata.BuildEnvironmentInfo().Replace(Environment.NewLine, " | "));
        Check(
            "程序集 Product 与显示名一致",
            AppMetadata.AssemblyProductName == AppMetadata.ProductDisplayName,
            AppMetadata.AssemblyProductName);
        Check(
            "程序集 Company 与作者一致",
            AppMetadata.AssemblyCompanyName == AppMetadata.Author,
            AppMetadata.AssemblyCompanyName);
        Check(
            "程序集 Title 与产品名一致",
            AppMetadata.AssemblyTitleName == AppMetadata.ProductName,
            AppMetadata.AssemblyTitleName);
        Check(
            "版权信息包含作者",
            AppMetadata.Copyright.Contains(AppMetadata.Author, StringComparison.Ordinal),
            AppMetadata.Copyright);
        Check(
            "设置区尾注格式",
            AppMetadata.AuthorFooterText == $"{AppMetadata.ProductName} {AppMetadata.VersionText} · by {AppMetadata.Author}",
            AppMetadata.AuthorFooterText);

        // ---------------------------------------------------------------
        // 1. 配置服务
        // ---------------------------------------------------------------
        report.AppendLine();
        report.AppendLine("== 配置服务 ==");
        var tempDirectory = Path.Combine(Path.GetTempPath(), "sonora-selftest-" + Guid.NewGuid().ToString("N"));
        var tempConfigPath = Path.Combine(tempDirectory, "config.json");

        try
        {
            Directory.CreateDirectory(tempDirectory);

            var service = new ConfigService(tempConfigPath);
            var config = new AppConfig
            {
                SelectedDeviceId = "test-device-id",
                LowVolumeThresholdDb = 62,
                SustainSeconds = 4.5,
                CalibrationOffsetDb = 104,
                IsTopmost = true,
                EnableBeep = true,
                IsSettingsExpanded = false,
                MiniWindowLeft = 120,
                MiniWindowTop = 40,
            };

            Check("配置写入", service.Save(config), service.LastError);

            var loaded = new ConfigService(tempConfigPath).Load();
            Check(
                "配置往返一致",
                Math.Abs(loaded.LowVolumeThresholdDb - 62) < 0.001
                && Math.Abs(loaded.SustainSeconds - 4.5) < 0.001
                && Math.Abs(loaded.CalibrationOffsetDb - 104) < 0.001
                && loaded.IsTopmost
                && loaded.EnableBeep
                && !loaded.IsSettingsExpanded
                && loaded.SelectedDeviceId == "test-device-id"
                && Math.Abs((loaded.MiniWindowLeft ?? -1) - 120) < 0.001,
                $"threshold={loaded.LowVolumeThresholdDb}, sustain={loaded.SustainSeconds}, offset={loaded.CalibrationOffsetDb}");

            File.WriteAllText(tempConfigPath, "{ this is not valid json ");
            var broken = new ConfigService(tempConfigPath);
            var recovered = broken.Load();
            Check(
                "损坏配置回退默认值且不抛异常",
                Math.Abs(recovered.LowVolumeThresholdDb - AppConfig.DefaultThresholdDb) < 0.001
                && !string.IsNullOrWhiteSpace(broken.LastError),
                broken.LastError);

            var outOfRange = Path.Combine(tempDirectory, "out-of-range.json");
            File.WriteAllText(outOfRange, """{"lowVolumeThresholdDb": 999, "sustainSeconds": -3, "calibrationOffsetDb": 1}""");
            var clamped = new ConfigService(outOfRange).Load();
            Check(
                "越界配置被夹紧到合法范围",
                clamped.LowVolumeThresholdDb <= AppConfig.MaxThresholdDb
                && clamped.SustainSeconds >= AppConfig.MinSustainSeconds
                && clamped.CalibrationOffsetDb >= AppConfig.MinCalibrationOffsetDb,
                $"threshold={clamped.LowVolumeThresholdDb}, sustain={clamped.SustainSeconds}, offset={clamped.CalibrationOffsetDb}");

            Check(
                "配置结构版本写入且往返一致",
                loaded.ConfigVersion == AppConfig.CurrentConfigVersion,
                $"configVersion={loaded.ConfigVersion}");

            var legacyPath = Path.Combine(tempDirectory, "legacy.json");
            File.WriteAllText(
                legacyPath,
                """{"version": 1, "lowVolumeThresholdDb": 60, "sustainSeconds": 2.5, "calibrationOffsetDb": 99}""");
            var legacy = new ConfigService(legacyPath).Load();
            Check(
                "旧版配置（无 configVersion）自动升级到当前版本并补齐默认日程",
                legacy.ConfigVersion == AppConfig.CurrentConfigVersion
                && Math.Abs(legacy.LowVolumeThresholdDb - 60) < 0.001
                && Math.Abs(legacy.CalibrationOffsetDb - 99) < 0.001
                && legacy.ScheduleEnabled
                && legacy.AutoEnterMiniMode
                && legacy.AutoHideToTrayOnEnd
                && legacy.ScheduleRules.Count == 2
                && legacy.ScheduleRules[0].StartTime == "06:30"
                && legacy.ScheduleRules[0].EndTime == "07:25"
                && legacy.ScheduleRules[1].StartTime == "07:00"
                && legacy.ScheduleRules[1].EndTime == "07:40",
                $"configVersion={legacy.ConfigVersion}, rules={legacy.ScheduleRules.Count}");

            // 日程规则修改（例如周日放假取消勾选周日）往返一致
            loaded.ScheduleRules[1].Days.Remove(DayOfWeek.Sunday);
            loaded.ScheduleEnabled = false;
            Check("修改后的日程配置写入", service.Save(loaded), service.LastError);
            var reloadedSchedule = new ConfigService(tempConfigPath).Load();
            Check(
                "日程规则修改与开关往返一致",
                !reloadedSchedule.ScheduleEnabled
                && reloadedSchedule.ScheduleRules.Count == 2
                && reloadedSchedule.ScheduleRules[1].Days.SequenceEqual([DayOfWeek.Saturday]),
                $"enabled={reloadedSchedule.ScheduleEnabled}, weekendDays={string.Join(",", reloadedSchedule.ScheduleRules[1].Days)}");

            var v2Path = Path.Combine(tempDirectory, "v2.json");
            File.WriteAllText(v2Path, """{"configVersion": 2, "lowVolumeThresholdDb": 58}""");
            var v2Loaded = new ConfigService(v2Path).Load();
            var v2DefaultOk = v2Loaded.ConfigVersion == AppConfig.CurrentConfigVersion
                              && v2Loaded.ShowSessionSummary
                              && Math.Abs(v2Loaded.LowVolumeThresholdDb - 58) < 0.001;
            v2Loaded.ShowSessionSummary = false;
            var v2SaveOk = new ConfigService(v2Path).Save(v2Loaded);
            var v2Reloaded = new ConfigService(v2Path).Load();
            Check(
                "v2 配置兼容自动补齐 ShowSessionSummary=true 且修改往返一致",
                v2DefaultOk && v2SaveOk && !v2Reloaded.ShowSessionSummary,
                $"version={v2Loaded.ConfigVersion}, default={v2DefaultOk}, reloaded={v2Reloaded.ShowSessionSummary}");
        }
        catch (Exception ex)
        {
            Fail("配置服务", ex.Message);
        }
        finally
        {
            try
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
            catch
            {
                // ignore
            }
        }

        // ---------------------------------------------------------------
        // 2. 低音量检测算法
        // ---------------------------------------------------------------
        report.AppendLine();
        report.AppendLine("== 低音量检测（持续判定 + 迟滞）==");

        try
        {
            const long tickMs = 50;

            // 2.1 只在持续 3 秒后才触发：2.95 秒时必须仍未触发
            var detector = new LowVolumeDetector
            {
                ThresholdDb = 55,
                HysteresisDb = 3,
                SustainSeconds = 3,
                RecoverySeconds = 0.5,
            };

            var triggeredTooEarly = false;
            var triggeredAt = -1L;
            for (long t = 0; t <= 2950; t += tickMs)
            {
                if (detector.Update(40, t).WarningStarted)
                {
                    triggeredTooEarly = true;
                }
            }

            Check("低于阈值 2.95 秒仍未触发（换气/停顿不误报）", !triggeredTooEarly && !detector.IsWarning);

            for (long t = 3000; t <= 3100 && !detector.IsWarning; t += tickMs)
            {
                if (detector.Update(40, t).WarningStarted)
                {
                    triggeredAt = t;
                }
            }

            Check("连续低于阈值满 3 秒后触发提醒", detector.IsWarning, triggeredAt >= 0 ? $"触发时刻 t={triggeredAt}ms" : null);

            // 2.2 迟滞：回升到阈值 +3dB 以下不解除
            var stayedWarning = true;
            long t2 = 3150;
            for (var i = 0; i < 20; i++)
            {
                stayedWarning &= detector.Update(57, t2).IsWarning;
                t2 += tickMs;
            }

            Check("回升到 57dB（阈值+2dB，未过迟滞线）仍保持提醒", stayedWarning && detector.IsWarning);

            // 2.3 回升到 60dB 但不足 0.5 秒 -> 不解除
            var stillWarning = true;
            for (var i = 0; i < 9; i++)
            {
                stillWarning &= detector.Update(60, t2).IsWarning;
                t2 += tickMs;
            }

            Check("回升到 60dB 仅 0.45 秒仍保持提醒", stillWarning && detector.IsWarning);

            // 2.4 继续 60dB，满 0.5 秒后解除
            var ended = false;
            for (var i = 0; i < 4; i++)
            {
                var result = detector.Update(60, t2);
                t2 += tickMs;
                if (result.WarningEnded)
                {
                    ended = true;
                    break;
                }
            }

            Check("回升到阈值+3dB 以上并持续 0.5 秒后解除提醒", ended && !detector.IsWarning);

            // 2.5 大声朗读永不触发
            var loudDetector = new LowVolumeDetector
            {
                ThresholdDb = 55,
                HysteresisDb = 3,
                SustainSeconds = 1,
                RecoverySeconds = 0.5,
            };

            var loudEverTriggered = false;
            for (long t = 0; t < 5000; t += tickMs)
            {
                loudEverTriggered |= loudDetector.Update(78, t).IsWarning;
            }

            Check("大声朗读不会产生任何提醒", !loudEverTriggered);

            // 2.6 短暂停顿后恢复：2.5 秒低音量 -> 0.5 秒正常 -> 重新计时
            var pauseDetector = new LowVolumeDetector
            {
                ThresholdDb = 55,
                HysteresisDb = 3,
                SustainSeconds = 3,
                RecoverySeconds = 0.5,
            };

            long t3 = 0;
            for (; t3 < 2500; t3 += tickMs)
            {
                pauseDetector.Update(40, t3);
            }

            for (var i = 0; i < 10; i++)
            {
                pauseDetector.Update(70, t3);
                t3 += tickMs;
            }

            var triggeredAfterPause = false;
            for (var i = 0; i < 30; i++)
            {
                triggeredAfterPause |= pauseDetector.Update(40, t3).WarningStarted;
                t3 += tickMs;
            }

            Check("句间短暂恢复会重置持续计时", !triggeredAfterPause && !pauseDetector.IsWarning);

            // 2.7 进度值范围
            var progressDetector = new LowVolumeDetector { ThresholdDb = 55, SustainSeconds = 3 };
            long t4 = 0;
            for (var i = 0; i < 30; i++)
            {
                progressDetector.Update(40, t4);
                t4 += tickMs;
            }

            Check(
                "持续进度位于 0~1 且与时间成比例",
                progressDetector.SustainProgress is > 0.4 and < 0.6,
                progressDetector.SustainProgress.ToString("0.00"));
        }
        catch (Exception ex)
        {
            Fail("低音量检测算法", ex.Message);
        }

        // ---------------------------------------------------------------
        // 3. 麦克风枚举 + 实时采样
        // ---------------------------------------------------------------
        report.AppendLine();
        report.AppendLine("== 音频采集（NAudio / WASAPI）==");

        try
        {
            using var audio = new AudioMonitorService();
            var devices = audio.GetCaptureDevices();
            Pass("麦克风枚举不抛异常", $"设备数（含默认项）={devices.Count}");

            foreach (var device in devices)
            {
                report.AppendLine($"       - {device.DisplayName}  [{device.Id}]");
            }

            var realDevice = devices.FirstOrDefault(device => !device.IsSystemDefault);
            if (realDevice is null && devices.Count <= 1)
            {
                Skip("实时 dB 采样", "本机未检测到麦克风");
            }
            else
            {
                var levels = new List<double>();
                var samples = 0;
                audio.LevelUpdated += (_, args) =>
                {
                    Interlocked.Increment(ref samples);
                    lock (levels)
                    {
                        levels.Add(args.Db);
                    }
                };

                try
                {
                    audio.Start(realDevice?.Id);
                    var stopwatch = Stopwatch.StartNew();
                    while (stopwatch.ElapsedMilliseconds < 1500)
                    {
                        Thread.Sleep(50);
                    }

                    audio.Stop();

                    lock (levels)
                    {
                        Check("实时 dB 采样（约 20 FPS 节流）", levels.Count >= 5, $"1.5 秒收到 {levels.Count} 帧");

                        if (levels.Count > 0)
                        {
                            Check(
                                "dB 值始终位于 20~120 区间",
                                levels.All(value => value >= AppConfig.MinLevelDb && value <= AppConfig.MaxLevelDb),
                                $"范围 {levels.Min():0.0} ~ {levels.Max():0.0} dB");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Skip("实时 dB 采样", ex.Message);
                }

                if (!audio.IsRunning)
                {
                    Pass("停止后可释放麦克风");
                }
                else
                {
                    Fail("停止后可释放麦克风", "IsRunning 仍为 true");
                }
            }
        }
        catch (Exception ex)
        {
            Fail("音频采集服务", ex.Message);
        }

        // ---------------------------------------------------------------
        // 4. 设计系统、声波控件、阈值定位、页面与 XAML 绑定零错误校验
        // ---------------------------------------------------------------
        report.AppendLine();
        report.AppendLine("== 设计系统与界面 ==");

        try
        {
            // 4.1 深浅色调色板键集合一致性
            var lightPalette = new ResourceDictionary { Source = SonoraThemeManager.LightPaletteUri };
            var darkPalette = new ResourceDictionary { Source = SonoraThemeManager.DarkPaletteUri };

            var lightKeys = lightPalette.Keys.Cast<object>().Select(k => k.ToString()!).OrderBy(s => s, StringComparer.Ordinal).ToList();
            var darkKeys = darkPalette.Keys.Cast<object>().Select(k => k.ToString()!).OrderBy(s => s, StringComparer.Ordinal).ToList();

            var missingInDark = lightKeys.Except(darkKeys, StringComparer.Ordinal).ToList();
            var missingInLight = darkKeys.Except(lightKeys, StringComparer.Ordinal).ToList();

            Check(
                "浅色与深色调色板键集合完全一致",
                lightKeys.Count > 0 && missingInDark.Count == 0 && missingInLight.Count == 0,
                $"Light={lightKeys.Count}, Dark={darkKeys.Count}");

            // 4.2 核心设计系统资源键可解析
            string[] requiredResourceKeys =
            [
                "SonoraStateIdleBrush",
                "SonoraStateNormalBrush",
                "SonoraStateCautionBrush",
                "SonoraStateCriticalBrush",
                "SonoraStateCriticalSolidBrush",
                "SonoraStateOnSolidBrush",
                "SonoraCardBackgroundBrush",
                "SonoraCardStrokeBrush",
                "SonoraNavCapsuleBackgroundBrush",
                "SonoraWaveNeutralBrush",
                "SonoraCardStyle",
                "SonoraStateCardStyle",
                "SonoraSettingsGroupStyle",
                "SonoraSubCardStyle",
                "SonoraPrimaryButtonStyle",
                "SonoraSecondaryButtonStyle",
                "SonoraTouchComboBoxStyle",
                "SonoraDayToggleButtonStyle",
                "SonoraStepButtonStyle",
                "SonoraSliderStyle",
                "SonoraNavBarStyle",
                "SonoraNavItemStyle",
                "SonoraToastStyle",
                "SonoraAmbientLayerStyle",
                "SonoraLogoPrimaryWaveGeometry",
            ];

            var missingKeys = requiredResourceKeys
                .Where(key => Application.Current?.TryFindResource(key) is null)
                .ToList();

            Check(
                "设计系统核心资源键全部可解析",
                missingKeys.Count == 0,
                missingKeys.Count == 0 ? $"已校验 {requiredResourceKeys.Length} 项" : "缺失：" + string.Join(", ", missingKeys));

            // 4.3 主题热切换事件与资源替换
            var paletteEventCount = 0;
            void OnPaletteChanged(object? _, ApplicationTheme __) => paletteEventCount++;
            SonoraThemeManager.PaletteChanged += OnPaletteChanged;
            try
            {
                SonoraThemeManager.ApplyPalette(ApplicationTheme.Dark);
                var darkNormal = Application.Current?.TryFindResource("SonoraStateNormalColor") as Color?;
                SonoraThemeManager.ApplyPalette(ApplicationTheme.Light);
                var lightNormal = Application.Current?.TryFindResource("SonoraStateNormalColor") as Color?;

                Check(
                    "SonoraThemeManager 深浅色调色板热切换生效",
                    paletteEventCount >= 2 && darkNormal != lightNormal,
                    $"events={paletteEventCount}, dark={darkNormal}, light={lightNormal}");
            }
            finally
            {
                SonoraThemeManager.PaletteChanged -= OnPaletteChanged;
            }
        }
        catch (Exception ex)
        {
            Fail("设计系统资源校验", ex.Message);
        }

        try
        {
            // 4.4 阈值标签左右边界夹紧校验（防止 20 dB / 120 dB 处裁切或与两端文字重叠）
            var offsetConverter = new ThresholdOffsetConverter();
            const double trackW = 460.0;
            const double labelW = 68.0;
            const double edgePad = 44.0;

            var leftMin = (double)offsetConverter.Convert([20.0, trackW, labelW], typeof(double), "44", CultureInfo.InvariantCulture);
            var leftMax = (double)offsetConverter.Convert([120.0, trackW, labelW], typeof(double), "44", CultureInfo.InvariantCulture);
            var leftMid = (double)offsetConverter.Convert([55.0, trackW, labelW], typeof(double), "44", CultureInfo.InvariantCulture);

            Check(
                "ThresholdOffsetConverter 左右边界夹紧防止裁切",
                leftMin >= edgePad - 0.01
                && leftMax <= (trackW - labelW - edgePad) + 0.01
                && leftMid > leftMin
                && leftMid < leftMax,
                $"min={leftMin:0.0}, mid={leftMid:0.0}, max={leftMax:0.0}");
        }
        catch (Exception ex)
        {
            Fail("阈值偏移转换器校验", ex.Message);
        }

        try
        {
            var meter = new LevelMeter
            {
                Width = 240,
                Height = 24,
                Value = 58,
                Threshold = 55,
            };
            meter.Measure(new Size(240, 24));
            meter.Arrange(new Rect(0, 0, 240, 24));
            meter.UpdateLayout();

            var bitmap = new RenderTargetBitmap(240, 24, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(meter);

            // 验证预警态与红屏警示态渲染不抛异常
            meter.IsPreWarning = true;
            bitmap.Render(meter);
            meter.IsPreWarning = false;
            meter.IsWarning = true;
            bitmap.Render(meter);
            Pass("自定义音量条三态渲染");
        }
        catch (Exception ex)
        {
            Fail("自定义音量条渲染", ex.Message);
        }

        try
        {
            var wave = new SoundWaveView
            {
                Width = 420,
                Height = 140,
                Level = 65,
                Threshold = 55,
            };
            wave.Measure(new Size(420, 140));
            wave.Arrange(new Rect(0, 0, 420, 140));
            wave.UpdateLayout();

            var waveBitmap = new RenderTargetBitmap(420, 140, 96, 96, PixelFormats.Pbgra32);
            // 空闲态
            waveBitmap.Render(wave);
            // 正常监测态
            wave.IsMonitoring = true;
            waveBitmap.Render(wave);
            // 预警缓冲态
            wave.IsPreWarning = true;
            waveBitmap.Render(wave);
            // 低音量警示态
            wave.IsPreWarning = false;
            wave.IsWarning = true;
            waveBitmap.Render(wave);

            Check(
                "声波动画控件四态渲染且隐藏/未加载时计时器保持暂停",
                !wave.IsAnimationRunning,
                $"IsAnimationRunning={wave.IsAnimationRunning}");
        }
        catch (Exception ex)
        {
            Fail("声波动画控件渲染", ex.Message);
        }

        try
        {
            var wordmark = new SonoraWordmark
            {
                PlayIntroAnimation = false,
                Height = 36,
            };
            wordmark.Measure(new Size(220, 36));
            wordmark.Arrange(new Rect(0, 0, 220, 36));
            wordmark.UpdateLayout();
            var wmBitmap = new RenderTargetBitmap(220, 36, 96, 96, PixelFormats.Pbgra32);
            wmBitmap.Render(wordmark);
            var lightLoaded = wordmark.CurrentImageSource is BitmapImage { PixelWidth: > 0, PixelHeight: > 0 };
            Check(
                "品牌透明 PNG 字标 SonoraWordmark 渲染与双主题资源就绪",
                lightLoaded
                && Application.GetResourceStream(new Uri(SonoraWordmark.LightWordmarkUriString, UriKind.Absolute)) is not null
                && Application.GetResourceStream(new Uri(SonoraWordmark.DarkWordmarkUriString, UriKind.Absolute)) is not null);
        }
        catch (Exception ex)
        {
            Fail("品牌矢量艺术字渲染", ex.Message);
        }

        var bindingErrors = new List<string>();
        var bindingListener = new BindingErrorCollector(bindingErrors);
        PresentationTraceSources.Refresh();
        var previousSwitchLevel = PresentationTraceSources.DataBindingSource.Switch.Level;
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error | SourceLevels.Warning;

        try
        {
            var smokeDir = Path.Combine(Path.GetTempPath(), "sonora-smoke-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(smokeDir);
            var smokeConfigPath = Path.Combine(smokeDir, "config.json");
            var smokeHistoryPath = Path.Combine(smokeDir, "history.json");
            var smokeConfigService = new ConfigService(smokeConfigPath);
            var smokeStatsService = new SessionStatsService(smokeHistoryPath);
            var noopShell = new NoopShellService();
            var noopWindowMode = new NoopWindowModeController();
            var smokeConfig = new AppConfig();
            using var smokeAudio = new AudioMonitorService();
            using var smokePower = new PowerService();
            using var smokeSchedule = new ScheduleService(
                smokeConfig,
                () => false,
                dispatcher: null,
                subscribeSystemEvents: false);
            using var viewModel = new MainViewModel(
                smokeConfig,
                smokeConfigService,
                smokeAudio,
                smokePower,
                smokeSchedule,
                smokeStatsService,
                noopWindowMode,
                noopShell);

            var mainWindow = new Views.MainWindow(viewModel);
            Pass("主窗口 XAML 加载（560x700 FluentWindow + Mica + 三栏胶囊导航）");

            // 验证全局蓝色声波图标已嵌入资源并绑定至主窗口
            using (var iconStream = AppIconHelper.OpenIconStream())
            {
                var decoder = new IconBitmapDecoder(
                    iconStream,
                    BitmapCreateOptions.PreservePixelFormat,
                    BitmapCacheOption.OnLoad);
                var widths = decoder.Frames.Select(f => f.PixelWidth).OrderBy(w => w).ToArray();
                int[] expectedWidths = [16, 24, 32, 48, 64, 256];
                Check(
                    "嵌入多分辨率应用图标包含 16/24/32/48/64/256 六帧",
                    widths.SequenceEqual(expectedWidths) && AppIconHelper.GetWindowIcon() is not null,
                    $"frames=[{string.Join(",", widths)}]");
            }

            // 切换三页并执行离屏布局，验证页面可见性与零绑定错误
            mainWindow.Measure(new Size(560, 700));
            mainWindow.Arrange(new Rect(0, 0, 560, 700));
            mainWindow.UpdateLayout();
            var homeVisible = mainWindow.HomePageView.Visibility == Visibility.Visible
                              && mainWindow.SettingsPageView.Visibility == Visibility.Collapsed
                              && mainWindow.AboutPageView.Visibility == Visibility.Collapsed;

            viewModel.CurrentPage = AppPage.Settings;
            mainWindow.UpdateLayout();
            var settingsVisible = mainWindow.SettingsPageView.Visibility == Visibility.Visible
                                  && mainWindow.HomePageView.Visibility == Visibility.Collapsed;

            // 写入一条历史记录，再展开列表与触发二次确认清空态，覆盖 SettingsPage 全分支绑定
            smokeStatsService.BeginSession("工作日早读", new DateTime(2026, 12, 9, 6, 30, 0));
            for (long t = 0; t <= 65_000; t += 1000)
            {
                smokeStatsService.RecordSample(68, 0.05, t, isWarning: false, warningStarted: false);
            }

            smokeStatsService.EndSession(persist: true, new DateTime(2026, 12, 9, 6, 31, 5));
            mainWindow.UpdateLayout();
            viewModel.ToggleHistoryExpandedCommand.Execute(null);
            mainWindow.UpdateLayout();
            viewModel.RequestClearHistoryCommand.Execute(null);
            mainWindow.UpdateLayout();
            viewModel.CancelClearHistoryCommand.Execute(null);
            mainWindow.UpdateLayout();

            viewModel.CurrentPage = AppPage.About;
            mainWindow.UpdateLayout();
            var aboutVisible = mainWindow.AboutPageView.Visibility == Visibility.Visible
                               && mainWindow.SettingsPageView.Visibility == Visibility.Collapsed;

            viewModel.CurrentPage = AppPage.Home;
            mainWindow.UpdateLayout();

            Check(
                "三栏导航切换时页面可见性正确",
                homeVisible && settingsVisible && aboutVisible,
                $"home={homeVisible}, settings={settingsVisible}, about={aboutVisible}");

            var miniWindow = new Views.MiniWindow(viewModel);
            miniWindow.Measure(new Size(472, 86));
            miniWindow.Arrange(new Rect(0, 0, 472, 86));
            miniWindow.UpdateLayout();

            Check(
                "窗口标题栏统一为 Sonora • 朗声（含迷你条标题）",
                mainWindow.Title == "Sonora • 朗声"
                && mainWindow.AppTitleBar.Title == "Sonora • 朗声"
                && miniWindow.Title == "Sonora • 朗声（迷你条）",
                $"main={mainWindow.Title}, bar={mainWindow.AppTitleBar.Title}, mini={miniWindow.Title}");

            Check(
                "主窗口与迷你条均已绑定全局应用图标",
                mainWindow.Icon is not null && miniWindow.Icon is not null,
                $"mainIcon={mainWindow.Icon is not null}, miniIcon={miniWindow.Icon is not null}");
            Pass("迷你条 XAML 加载与布局");

            // 验证关于页打开配置文件夹、打开简报归档目录、复制路径、复制版本环境信息与手动下载命令
            viewModel.OpenConfigFolderCommand.Execute(null);
            viewModel.OpenReportsFolderCommand.Execute(null);
            viewModel.CopyReportsPathCommand.Execute(null);
            var copiedReportsPath = noopShell.LastCopiedText;
            viewModel.CopyVersionInfoCommand.Execute(null);
            var copiedVersionText = noopShell.LastCopiedText;
            viewModel.OpenManualDownloadCommand.Execute(null);
            var openedReleasesUrl = noopShell.LastOpenedUrl;
            mainWindow.UpdateLayout();
            Check(
                "关于页交互命令正确调用 IShellService",
                noopShell.LastRevealedPath == smokeConfigPath
                && noopShell.LastOpenedDirectory == viewModel.ReportsDirectoryPath
                && copiedReportsPath == viewModel.ReportsDirectoryPath
                && viewModel.IsReportsPathCopied
                && viewModel.CopyReportsPathButtonText == "已复制"
                && !string.IsNullOrWhiteSpace(copiedVersionText)
                && copiedVersionText.Contains(AppMetadata.FullVersion, StringComparison.Ordinal)
                && viewModel.IsVersionInfoCopied
                && viewModel.CopyVersionInfoBadgeText == "已复制"
                && openedReleasesUrl == AppMetadata.ReleasesUrl
                && viewModel.CheckUpdateButtonText == "检查更新",
                $"reports={viewModel.ReportsDirectoryPath}, releases={openedReleasesUrl}");

            Check(
                "ViewModel 暴露的元信息与未监测读数正确",
                viewModel.AuthorFooterText == AppMetadata.AuthorFooterText
                && viewModel.AppTitle == AppMetadata.ProductName
                && viewModel.CurrentDbText == "--",
                $"{viewModel.AuthorFooterText}, idle={viewModel.CurrentDbText}");

            Check(
                "设置项与早读日程规则已绑定到 ViewModel",
                viewModel.Devices.Count > 0
                && Math.Abs(viewModel.LowVolumeThresholdDb - AppConfig.DefaultThresholdDb) < 0.001
                && Math.Abs(viewModel.CalibrationOffsetDb - AppConfig.DefaultCalibrationOffsetDb) < 0.001
                && viewModel.ScheduleRules.Count == 2
                && !string.IsNullOrWhiteSpace(viewModel.ScheduleStatusText),
                $"设备项={viewModel.Devices.Count}, 日程规则={viewModel.ScheduleRules.Count}");

            // 验证大屏滑块 +/- 微调命令
            var thresholdBefore = viewModel.LowVolumeThresholdDb;
            viewModel.IncreaseThresholdCommand.Execute(null);
            viewModel.DecreaseThresholdCommand.Execute(null);
            var sustainBefore = viewModel.SustainSeconds;
            viewModel.IncreaseSustainSecondsCommand.Execute(null);
            var sustainIncreased = viewModel.SustainSeconds;
            viewModel.DecreaseSustainSecondsCommand.Execute(null);
            var offsetBefore = viewModel.CalibrationOffsetDb;
            viewModel.IncreaseCalibrationOffsetCommand.Execute(null);
            viewModel.DecreaseCalibrationOffsetCommand.Execute(null);
            Check(
                "滑块 +/- 微调命令步进与往返正确",
                Math.Abs(viewModel.LowVolumeThresholdDb - thresholdBefore) < 0.001
                && Math.Abs(sustainIncreased - (sustainBefore + 0.5)) < 0.001
                && Math.Abs(viewModel.SustainSeconds - sustainBefore) < 0.001
                && Math.Abs(viewModel.CalibrationOffsetDb - offsetBefore) < 0.001);

            // 验证 WorkArea 边界校验与迷你条顶部吸附
            var mockWorkArea = new Rect(0, 0, 1280, 720);
            var snapped = WindowBoundsHelper.SnapMiniToTopAndClamp(400, 16, 472, 86, mockWorkArea);
            Check(
                "迷你条靠近工作区顶部自动吸附",
                Math.Abs((snapped.Top + WindowBoundsHelper.DefaultMiniVisualMargin) - (mockWorkArea.Top + WindowBoundsHelper.DefaultMiniTopSnapOffset)) < 0.01,
                $"top={snapped.Top}");

            var recoveredPos = WindowBoundsHelper.ResolveMiniPosition((3200, 1400), 472, 86, mockWorkArea);
            Check(
                "跨分辨率/高缩放越界位置自动回退至顶部正中",
                recoveredPos.Left >= mockWorkArea.Left - WindowBoundsHelper.DefaultMiniVisualMargin
                && recoveredPos.Left + 472 <= mockWorkArea.Right + WindowBoundsHelper.DefaultMiniVisualMargin
                && Math.Abs((recoveredPos.Top + WindowBoundsHelper.DefaultMiniVisualMargin) - (mockWorkArea.Top + WindowBoundsHelper.DefaultMiniTopSnapOffset)) < 0.01,
                $"left={recoveredPos.Left}, top={recoveredPos.Top}");

            var clampedMain = WindowBoundsHelper.ClampToWorkArea(-300, 900, 560, 700, mockWorkArea);
            Check(
                "主窗口越界位置按 WorkArea 严格夹紧",
                clampedMain.Left >= mockWorkArea.Left
                && clampedMain.Left + 560 <= mockWorkArea.Right
                && clampedMain.Top >= mockWorkArea.Top
                && clampedMain.Top + 700 <= mockWorkArea.Bottom,
                $"left={clampedMain.Left}, top={clampedMain.Top}");

            // 验证简报浮窗三态、预览态离屏布局与右上角安全定位
            var summaryWindow = new Views.SessionSummaryWindow();
            SessionReport[] summarySamples =
            [
                new SessionReport
                {
                    StartedAt = new DateTime(2026, 12, 9, 6, 30, 0),
                    EndedAt = new DateTime(2026, 12, 9, 7, 25, 0),
                    SourceLabel = "工作日早读",
                    EffectiveDurationSeconds = 3300,
                    ComplianceRate = 94.5,
                    AlertCount = 1,
                    AverageDecibels = 69.2,
                },
                new SessionReport
                {
                    StartedAt = new DateTime(2026, 12, 9, 7, 0, 0),
                    EndedAt = new DateTime(2026, 12, 9, 7, 40, 0),
                    SourceLabel = "周末早读",
                    EffectiveDurationSeconds = 2400,
                    ComplianceRate = 82.0,
                    AlertCount = 4,
                    AverageDecibels = 62.5,
                },
                new SessionReport
                {
                    StartedAt = new DateTime(2026, 12, 9, 8, 0, 0),
                    EndedAt = new DateTime(2026, 12, 9, 8, 10, 0),
                    SourceLabel = "手动监测",
                    EffectiveDurationSeconds = 600,
                    ComplianceRate = 64.0,
                    AlertCount = 7,
                    AverageDecibels = 52.3,
                },
            ];

            foreach (var sample in summarySamples)
            {
                summaryWindow.ViewModel.Update(sample, isPreview: sample.ComplianceRate < 70);
                summaryWindow.Measure(new Size(summaryWindow.Width, double.PositiveInfinity));
                var desiredH = summaryWindow.DesiredSize.Height > 0 ? summaryWindow.DesiredSize.Height : 230;
                summaryWindow.Arrange(new Rect(0, 0, summaryWindow.Width, desiredH));
                summaryWindow.UpdateLayout();
            }

            summaryWindow.AllowClose = true;
            summaryWindow.Close();

            var summaryPosLarge = WindowBoundsHelper.GetSummaryPosition(424, 230, mockWorkArea);
            var smallWorkArea = new Rect(0, 0, 500, 400);
            var summaryPosSmall = WindowBoundsHelper.GetSummaryPosition(424, 230, smallWorkArea);
            Check(
                "简报浮窗右上角坐标在常规屏与小屏均位于 WorkArea 内",
                summaryPosLarge.Left + 424 - WindowBoundsHelper.DefaultSummaryVisualMargin <= mockWorkArea.Right
                && summaryPosLarge.Left >= mockWorkArea.Width * 0.5
                && summaryPosLarge.Top + WindowBoundsHelper.DefaultSummaryVisualMargin >= mockWorkArea.Top
                && summaryPosSmall.Left + WindowBoundsHelper.DefaultSummaryVisualMargin >= smallWorkArea.Left
                && summaryPosSmall.Left + 424 - WindowBoundsHelper.DefaultSummaryVisualMargin <= smallWorkArea.Right,
                $"large=({summaryPosLarge.Left},{summaryPosLarge.Top}), small=({summaryPosSmall.Left},{summaryPosSmall.Top})");

            viewModel.PreviewSessionSummaryCommand.Execute(null);
            Check(
                "设置页「预览简报弹窗」命令触发简报展示",
                noopWindowMode.ShowSessionSummaryCallCount == 1 && noopWindowMode.LastSummaryIsPreview,
                $"calls={noopWindowMode.ShowSessionSummaryCallCount}, preview={noopWindowMode.LastSummaryIsPreview}");

            Check(
                "全页面与窗口布局期间无 XAML 数据绑定错误",
                bindingErrors.Count == 0,
                bindingErrors.Count == 0 ? "0 errors" : string.Join(" | ", bindingErrors.Take(3)));

            try
            {
                var smokeDirectory = Path.GetDirectoryName(smokeConfigPath);
                if (!string.IsNullOrWhiteSpace(smokeDirectory) && Directory.Exists(smokeDirectory))
                {
                    Directory.Delete(smokeDirectory, recursive: true);
                }
            }
            catch
            {
                // ignore
            }
        }
        catch (Exception ex)
        {
            Fail("XAML 加载", ex.Message);
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingListener);
            PresentationTraceSources.DataBindingSource.Switch.Level = previousSwitchLevel;
        }

        // ---------------------------------------------------------------
        // 5. 单实例唤醒、托盘资源与早读日程自动启停状态机
        // ---------------------------------------------------------------
        report.AppendLine();
        report.AppendLine("== 单实例唤醒、托盘与早读日程引擎 ==");

        try
        {
            var suffix = Guid.NewGuid().ToString("N");
            var testMutexName = $@"Local\Sonora.SelfTest.Mutex.{suffix}";
            var testWakeName = $@"Local\Sonora.SelfTest.Wake.{suffix}";

            using (var primary = new SingleInstanceService(testMutexName, testWakeName))
            {
                using var wakeSignalReceived = new ManualResetEventSlim(false);
                primary.WakeRequested += (_, _) => wakeSignalReceived.Set();

                var firstAcquired = primary.TryAcquire();
                // 命名 Mutex 在同一线程可重入，需在另一线程模拟第二进程抢占验证互斥
                var secondAcquired = true;
                var checkThread = new Thread(() =>
                {
                    using var secondary = new SingleInstanceService(testMutexName, testWakeName);
                    secondAcquired = secondary.TryAcquire();
                });
                checkThread.Start();
                checkThread.Join(TimeSpan.FromSeconds(2));

                var signaled = SingleInstanceService.SignalExistingInstance(testWakeName);
                var woke = wakeSignalReceived.Wait(TimeSpan.FromSeconds(2));

                Check(
                    "单实例互斥锁与跨进程唤醒信号生效",
                    firstAcquired && !secondAcquired && signaled && woke,
                    $"first={firstAcquired}, second={secondAcquired}, signaled={signaled}, woke={woke}");
            }

            using var reacquired = new SingleInstanceService(testMutexName, testWakeName);
            Check("单实例释放后可重新获取互斥锁", reacquired.TryAcquire());
        }
        catch (Exception ex)
        {
            Fail("单实例唤醒校验", ex.Message);
        }

        try
        {
            var longText = new string('朗', 80);
            var truncated = TrayService.TruncateTooltip(longText);
            using var iconStream = AppIconHelper.OpenIconStream();
            using var drawingIcon = new System.Drawing.Icon(iconStream);
            Check(
                "托盘图标加载与悬停提示 63 字符安全截断",
                truncated.Length == TrayService.MaxTooltipLength && drawingIcon.Width > 0,
                $"tooltipLen={truncated.Length}, iconSize={drawingIcon.Width}x{drawingIcon.Height}");
        }
        catch (Exception ex)
        {
            Fail("托盘资源校验", ex.Message);
        }

        try
        {
            // 2026-12-07 是周一
            var fakeNow = new DateTime(2026, 12, 7, 6, 29, 0);
            var mockMonitoring = false;
            var mockMiniMode = false;
            var mockVisible = false;
            var startCount = 0;
            var stopCount = 0;

            var schedConfig = new AppConfig();
            using var scheduler = new ScheduleService(
                schedConfig,
                () => mockMonitoring,
                dispatcher: null,
                nowProvider: () => fakeNow,
                subscribeSystemEvents: false);

            scheduler.ScheduleStartRequested += (_, args) =>
            {
                startCount++;
                mockMonitoring = true;
                if (args.AutoEnterMiniMode)
                {
                    mockMiniMode = true;
                    mockVisible = true;
                }

                args.Succeeded = true;
            };

            scheduler.ScheduleStopRequested += (_, args) =>
            {
                stopCount++;
                mockMonitoring = false;
                if (args.AutoHideToTray)
                {
                    mockMiniMode = false;
                    mockVisible = false;
                }
            };

            // 5.1 06:29 尚未开始
            scheduler.EvaluateNow();
            Check(
                "06:29 非早读时段不自动开启监测",
                !mockMonitoring && startCount == 0 && scheduler.StatusSummary.Contains("今日 06:30", StringComparison.Ordinal),
                scheduler.StatusSummary);

            // 5.2 06:30 工作日早读开始 -> 自动监测 + 进入迷你条
            fakeNow = new DateTime(2026, 12, 7, 6, 30, 0);
            scheduler.EvaluateNow();
            Check(
                "工作日 06:30 自动开启监测并进入迷你条",
                mockMonitoring && mockMiniMode && startCount == 1 && scheduler.HasActiveAutoSession,
                scheduler.StatusSummary);

            // 5.3 07:25 结束 -> 停止监测并隐藏回托盘
            fakeNow = new DateTime(2026, 12, 7, 7, 25, 0);
            scheduler.EvaluateNow();
            Check(
                "工作日 07:25 自动停止采集并隐藏至托盘",
                !mockMonitoring && !mockMiniMode && !mockVisible && stopCount == 1 && !scheduler.HasActiveAutoSession,
                scheduler.StatusSummary);

            // 5.4 手动覆盖防冲突：周二 06:30 自动开始，06:40 用户手动暂停 -> 06:45/07:20 不重启 -> 周三 06:30 恢复自动触发
            fakeNow = new DateTime(2026, 12, 8, 6, 30, 0);
            scheduler.EvaluateNow();
            var tuesdayStarted = mockMonitoring && startCount == 2;

            fakeNow = new DateTime(2026, 12, 8, 6, 40, 0);
            mockMonitoring = false;
            scheduler.NotifyManualStop();
            var overridden = scheduler.IsRuleManuallyOverridden(new DateOnly(2026, 12, 8), ScheduleRule.WeekdayDefaultId);

            fakeNow = new DateTime(2026, 12, 8, 6, 45, 0);
            scheduler.EvaluateNow();
            fakeNow = new DateTime(2026, 12, 8, 7, 20, 0);
            scheduler.EvaluateNow();
            var stayedStoppedDuringOverride = !mockMonitoring && startCount == 2;

            fakeNow = new DateTime(2026, 12, 9, 6, 30, 0);
            scheduler.EvaluateNow();
            var resumedNextDay = mockMonitoring && startCount == 3;

            Check(
                "时段内手动暂停标记覆盖且当日不强制重启，次日自动失效",
                tuesdayStarted && overridden && stayedStoppedDuringOverride && resumedNextDay,
                $"overridden={overridden}, startCount={startCount}");

            // 5.5 休眠跨时段唤醒：周三 08:30 唤醒后立刻停止自动会话
            fakeNow = new DateTime(2026, 12, 9, 8, 30, 0);
            scheduler.EvaluateNow();
            Check(
                "休眠跨越结束时间唤醒后立即停止并隐藏",
                !mockMonitoring && stopCount == 2 && !scheduler.HasActiveAutoSession);

            // 5.6 非早读时段手动启动绝不误停
            fakeNow = new DateTime(2026, 12, 9, 10, 0, 0);
            mockMonitoring = true;
            scheduler.NotifyManualStart();
            fakeNow = new DateTime(2026, 12, 9, 10, 5, 0);
            scheduler.EvaluateNow();
            Check(
                "非早读时段手动监测不会被调度器误停",
                mockMonitoring && stopCount == 2);
            mockMonitoring = false;

            // 5.7 周末规则 + 取消周日勾选
            fakeNow = new DateTime(2026, 12, 12, 7, 0, 0); // 周六
            scheduler.EvaluateNow();
            var saturdayStarted = mockMonitoring && startCount == 4;
            fakeNow = new DateTime(2026, 12, 12, 7, 40, 0);
            scheduler.EvaluateNow();

            schedConfig.ScheduleRules[1].Days.Remove(DayOfWeek.Sunday);
            scheduler.NotifyRulesChanged(schedConfig.ScheduleRules[1].Id);
            fakeNow = new DateTime(2026, 12, 13, 7, 0, 0); // 周日
            scheduler.EvaluateNow();
            Check(
                "周末规则周六正常触发且取消勾选周日后不触发",
                saturdayStarted && !mockMonitoring && startCount == 4);

            // 5.8 托盘待机状态下完全释放 WasapiCapture 与防息屏锁
            using var standbyAudio = new AudioMonitorService();
            using var standbyPower = new PowerService();
            standbyPower.KeepAwake();
            standbyPower.Release();
            standbyAudio.Stop();
            Check(
                "托盘待机状态下完全释放音频采集与防息屏锁",
                !standbyAudio.IsRunning && !standbyPower.IsActive);
        }
        catch (Exception ex)
        {
            Fail("早读日程状态机校验", ex.Message);
        }

        // ---------------------------------------------------------------
        // 6. 早读统计简报、异常时段剔除与 history.json 持久化
        // ---------------------------------------------------------------
        report.AppendLine();
        report.AppendLine("== 早读统计简报与历史持久化 ==");

        var statsTempDir = Path.Combine(Path.GetTempPath(), "sonora-stats-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(statsTempDir);
            var historyPath = Path.Combine(statsTempDir, "history.json");
            var fakeSessionNow = new DateTime(2026, 12, 9, 6, 30, 0);
            var stats = new SessionStatsService(historyPath, () => fakeSessionNow);

            // 6.1 有效时长不足 60 秒不生成简报
            stats.BeginSession("手动监测", fakeSessionNow);
            for (long t = 0; t <= 59_000; t += 1000)
            {
                stats.RecordSample(68, 0.05, t, isWarning: false, warningStarted: false);
            }

            var shortReport = stats.EndSession(persist: true, fakeSessionNow.AddSeconds(59));
            Check(
                "有效时长不足 60 秒时不生成也不写入 history.json",
                shortReport is null && stats.History.Count == 0 && !File.Exists(historyPath),
                $"shortReportNull={shortReport is null}, fileExists={File.Exists(historyPath)}");

            // 6.2 静音/无信号/断流时段剔除，且有效时段达标率与平均分贝不受拉低
            stats.BeginSession("工作日早读", fakeSessionNow);
            long sampleClock = 0;
            // 40 秒正常有效采样（70 dB）
            for (var i = 0; i <= 40; i++)
            {
                stats.RecordSample(70, 0.05, sampleClock, isWarning: false, warningStarted: false, isMuted: false);
                sampleClock += 1000;
            }

            // 15 秒系统静音（期间夹杂低音量警示，必须全部剔除）
            for (var i = 0; i < 15; i++)
            {
                stats.RecordSample(30, 0.05, sampleClock, isWarning: true, warningStarted: i == 0, isMuted: true);
                sampleClock += 1000;
            }

            // 15 秒无信号（rms = 0，同样必须剔除）
            for (var i = 0; i < 15; i++)
            {
                stats.RecordSample(20, 0.0, sampleClock, isWarning: true, warningStarted: i == 0, isMuted: false);
                sampleClock += 1000;
            }

            // 20 秒断流跳跃 + 20 秒恢复有效采样（70 dB）
            sampleClock += 20_000;
            for (var i = 0; i <= 20; i++)
            {
                stats.RecordSample(70, 0.05, sampleClock, isWarning: false, warningStarted: false, isMuted: false);
                sampleClock += 1000;
            }

            var filteredReport = stats.EndSession(persist: false, fakeSessionNow.AddMinutes(3));
            Check(
                "静音/无信号/断流时段不计入有效时长，也不拉低达标率与平均分贝",
                filteredReport is not null
                && Math.Abs(filteredReport.EffectiveDurationSeconds - 60.0) < 0.01
                && Math.Abs(filteredReport.ComplianceRate - 100.0) < 0.01
                && filteredReport.AlertCount == 0
                && Math.Abs(filteredReport.AverageDecibels - 70.0) < 0.01,
                filteredReport is null
                    ? "null"
                    : $"dur={filteredReport.EffectiveDurationSeconds}s, rate={filteredReport.ComplianceRate}%, alerts={filteredReport.AlertCount}, avg={filteredReport.AverageDecibels}");

            // 6.3 确定性指标计算（100s = 75s*70dB + 10s*45dB(警告) + 5s*70dB + 10s*45dB(警告)）
            stats.BeginSession("工作日早读", fakeSessionNow);
            long detT = 0;
            stats.RecordSample(70, 0.05, detT, isWarning: false, warningStarted: false);
            for (var i = 0; i < 75; i++)
            {
                detT += 1000;
                stats.RecordSample(70, 0.05, detT, isWarning: false, warningStarted: false);
            }

            for (var i = 0; i < 10; i++)
            {
                detT += 1000;
                stats.RecordSample(45, 0.01, detT, isWarning: true, warningStarted: i == 0);
            }

            for (var i = 0; i < 5; i++)
            {
                detT += 1000;
                stats.RecordSample(70, 0.05, detT, isWarning: false, warningStarted: false);
            }

            for (var i = 0; i < 10; i++)
            {
                detT += 1000;
                stats.RecordSample(45, 0.01, detT, isWarning: true, warningStarted: i == 0);
            }

            var detReport = stats.EndSession(persist: true, fakeSessionNow.AddSeconds(100));
            var ratingChecks = new SessionReport { ComplianceRate = 90.0 }.ComplianceLevel == SessionComplianceLevel.Good
                               && new SessionReport { ComplianceRate = 75.0 }.ComplianceLevel == SessionComplianceLevel.Steady
                               && new SessionReport { ComplianceRate = 74.9 }.ComplianceLevel == SessionComplianceLevel.NeedsImprovement;
            Check(
                "达标率、提醒次数、加权平均分贝与三档评级计算确定性一致",
                detReport is not null
                && Math.Abs(detReport.EffectiveDurationSeconds - 100.0) < 0.01
                && Math.Abs(detReport.ComplianceRate - 80.0) < 0.01
                && detReport.AlertCount == 2
                && Math.Abs(detReport.AverageDecibels - 65.0) < 0.01
                && ratingChecks,
                detReport is null
                    ? "null"
                    : $"dur={detReport.EffectiveDurationSeconds}s, rate={detReport.ComplianceRate}%, alerts={detReport.AlertCount}, avg={detReport.AverageDecibels}");

            // 6.4 60 条滚动上限 + 往返一致性 + 损坏文件容错 + 清空
            for (var idx = 1; idx <= 65; idx++)
            {
                var start = new DateTime(2026, 12, 10, 6, 30, 0).AddMinutes(idx * 5);
                stats.BeginSession($"第{idx}次", start);
                for (long t = 0; t <= 60_000; t += 1000)
                {
                    stats.RecordSample(66, 0.04, t, isWarning: false, warningStarted: false);
                }

                stats.EndSession(persist: true, start.AddMinutes(1));
            }

            var reloadedStats = new SessionStatsService(historyPath);
            Check(
                "history.json 往返读写且最多滚动保留最近 60 条记录",
                reloadedStats.History.Count == SessionStatsService.MaxHistoryCount
                && reloadedStats.LatestReport?.SourceLabel == "第65次"
                && reloadedStats.History[^1].SourceLabel == "第6次",
                $"count={reloadedStats.History.Count}, latest={reloadedStats.LatestReport?.SourceLabel}, oldest={reloadedStats.History[^1].SourceLabel}");

            File.WriteAllText(historyPath, "{ broken history json ");
            var brokenStats = new SessionStatsService(historyPath);
            var backupPath = Path.Combine(statsTempDir, "history.bad.json");
            Check(
                "损坏 history.json 自动忽略并备份重建，不抛异常",
                brokenStats.History.Count == 0
                && !string.IsNullOrWhiteSpace(brokenStats.LastError)
                && File.Exists(backupPath),
                brokenStats.LastError);

            // 损坏恢复后仍可正常写入与清空
            brokenStats.BeginSession("恢复后", fakeSessionNow);
            for (long t = 0; t <= 60_000; t += 1000)
            {
                brokenStats.RecordSample(68, 0.05, t, isWarning: false, warningStarted: false);
            }

            brokenStats.EndSession(persist: true, fakeSessionNow.AddMinutes(1));
            var clearOk = brokenStats.ClearHistory();
            var afterClear = new SessionStatsService(historyPath);
            Check(
                "清空历史后落盘为空且重载为 0 条",
                clearOk && afterClear.History.Count == 0,
                $"afterClear={afterClear.History.Count}");

            // 6.5 退出静默保护：Shutdown() 满 60 秒仅静默落盘，不弹窗
            var shutdownConfigPath = Path.Combine(statsTempDir, "shutdown-config.json");
            var shutdownHistoryPath = Path.Combine(statsTempDir, "shutdown-history.json");
            var shutdownStats = new SessionStatsService(shutdownHistoryPath);
            var shutdownWindowMode = new NoopWindowModeController();
            using (var shutdownAudio = new AudioMonitorService())
            using (var shutdownPower = new PowerService())
            using (var shutdownSchedule = new ScheduleService(new AppConfig(), () => false, dispatcher: null, subscribeSystemEvents: false))
            using (var shutdownVm = new MainViewModel(
                       new AppConfig { ShowSessionSummary = true },
                       new ConfigService(shutdownConfigPath),
                       shutdownAudio,
                       shutdownPower,
                       shutdownSchedule,
                       shutdownStats,
                       shutdownWindowMode,
                       new NoopShellService()))
            {
                shutdownStats.BeginSession("工作日早读", fakeSessionNow);
                for (long t = 0; t <= 65_000; t += 1000)
                {
                    shutdownStats.RecordSample(70, 0.05, t, isWarning: false, warningStarted: false);
                }

                shutdownVm.Shutdown();
            }

            var shutdownReloaded = new SessionStatsService(shutdownHistoryPath);
            Check(
                "退出流程 Shutdown() 满 60 秒仅静默落盘，绝不弹出简报浮窗",
                shutdownReloaded.History.Count == 1 && shutdownWindowMode.ShowSessionSummaryCallCount == 0,
                $"saved={shutdownReloaded.History.Count}, popupCalls={shutdownWindowMode.ShowSessionSummaryCallCount}");

            // 6.6 同日多场汇总 HTML 归档、原子写入、跨日隔离与示例报告预览导出
            var dailyDir = Path.Combine(statsTempDir, "daily-check");
            var dailyHistoryPath = Path.Combine(dailyDir, "history.json");
            var dailyStats = new SessionStatsService(dailyHistoryPath);

            // 前一日记录（2026-12-08）
            var prevDay = new DateTime(2026, 12, 8, 6, 30, 0);
            dailyStats.BeginSession("前日早读", prevDay);
            for (long t = 0; t <= 60_000; t += 1000)
            {
                dailyStats.RecordSample(65, 0.04, t, isWarning: false, warningStarted: false);
            }

            dailyStats.EndSession(persist: true, prevDay.AddMinutes(1));

            // 当日第一场（2026-12-09：100s，100% 达标，70 dB）
            var dayOneStart = new DateTime(2026, 12, 9, 6, 30, 0);
            dailyStats.BeginSession("工作日早读", dayOneStart);
            for (long t = 0; t <= 100_000; t += 1000)
            {
                dailyStats.RecordSample(70, 0.05, t, isWarning: false, warningStarted: false);
            }

            dailyStats.EndSession(persist: true, dayOneStart.AddMinutes(2));

            // 当日第二场（2026-12-09：100s，70% 达标，60 dB，2 次提醒）
            var dayTwoStart = new DateTime(2026, 12, 9, 7, 30, 0);
            dailyStats.BeginSession("手动监测", dayTwoStart);
            long d2T = 0;
            dailyStats.RecordSample(60, 0.03, d2T, isWarning: false, warningStarted: false);
            for (var i = 0; i < 70; i++)
            {
                d2T += 1000;
                dailyStats.RecordSample(60, 0.03, d2T, isWarning: false, warningStarted: false);
            }

            for (var i = 0; i < 15; i++)
            {
                d2T += 1000;
                dailyStats.RecordSample(60, 0.03, d2T, isWarning: true, warningStarted: i == 0);
            }

            for (var i = 0; i < 15; i++)
            {
                d2T += 1000;
                dailyStats.RecordSample(60, 0.03, d2T, isWarning: true, warningStarted: i == 0);
            }

            dailyStats.EndSession(persist: true, dayTwoStart.AddMinutes(2));

            var expectedHtmlPath = dailyStats.DailyExporter.GetDailyReportPath(new DateOnly(2026, 12, 9));
            var tmpLeftover = File.Exists(expectedHtmlPath + ".tmp");
            var htmlExists = File.Exists(expectedHtmlPath);
            var htmlContent = htmlExists ? File.ReadAllText(expectedHtmlPath, Encoding.UTF8) : string.Empty;

            // 同日两场加权综合达标率 = (100*100 + 70*100)/200 = 85%，综合平均音量 = 65.0 dB，总提醒 = 2 次，总时长 = 3 分 20 秒
            var dailyHtmlValid = htmlExists
                                 && !tmpLeftover
                                 && htmlContent.Contains("Sonora · 早读每日简报", StringComparison.Ordinal)
                                 && htmlContent.Contains("2026 年 12 月 09 日", StringComparison.Ordinal)
                                 && htmlContent.Contains("星期三", StringComparison.Ordinal)
                                 && htmlContent.Contains("当日共 2 场有效监测", StringComparison.Ordinal)
                                 && htmlContent.Contains("工作日早读", StringComparison.Ordinal)
                                 && htmlContent.Contains("手动监测", StringComparison.Ordinal)
                                 && !htmlContent.Contains("前日早读", StringComparison.Ordinal)
                                 && htmlContent.Contains("3 分 20 秒", StringComparison.Ordinal)
                                 && htmlContent.Contains("85%", StringComparison.Ordinal)
                                 && htmlContent.Contains("65.0 dB", StringComparison.Ordinal)
                                 && htmlContent.Contains("2 次", StringComparison.Ordinal)
                                 && htmlContent.Contains("rate-text tone-good", StringComparison.Ordinal)
                                 && htmlContent.Contains("rate-text tone-low", StringComparison.Ordinal)
                                 && htmlContent.Contains("@media (prefers-color-scheme: dark)", StringComparison.Ordinal)
                                 && htmlContent.Contains("@media print", StringComparison.Ordinal)
                                 && htmlContent.Contains("Generated by Sonora · Samiko", StringComparison.Ordinal);

            Check(
                "同日多条记录自动汇总导出 Reports\\YYYY-MM-DD.html 且隔离跨日数据",
                dailyHtmlValid,
                $"exists={htmlExists}, tmp={tmpLeftover}, path={expectedHtmlPath}");

            var historyCountBeforeSample = dailyStats.History.Count;
            var samplePath = dailyStats.DailyExporter.ExportSampleReport(new DateOnly(2026, 12, 9));
            var sampleReloaded = new SessionStatsService(dailyHistoryPath);
            var sampleValid = samplePath is not null
                              && File.Exists(samplePath)
                              && File.ReadAllText(samplePath, Encoding.UTF8).Contains("示例预览", StringComparison.Ordinal)
                              && sampleReloaded.History.Count == historyCountBeforeSample;
            Check(
                "示例简报导出独立生成 HTML 文件且不污染 history.json",
                sampleValid,
                $"samplePath={samplePath}, historyCount={sampleReloaded.History.Count}");
        }
        catch (Exception ex)
        {
            Fail("早读统计简报与历史持久化", ex.Message);
        }
        finally
        {
            try
            {
                if (Directory.Exists(statsTempDir))
                {
                    Directory.Delete(statsTempDir, recursive: true);
                }
            }
            catch
            {
                // ignore
            }
        }

        // ---------------------------------------------------------------
        // 7. 自更新服务、版本号比对、多源降级与 SHA-256 强制校验
        // ---------------------------------------------------------------
        report.AppendLine();
        report.AppendLine("== 自更新服务与 SHA-256 校验 ==");

        var updateTempDir = Path.Combine(Path.GetTempPath(), "sonora-update-selftest-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(updateTempDir);

            // 7.1 更新源常量与超时配置
            Check(
                "更新源优先级与超时配置符合规范",
                UpdateSources.DefaultSources.Count == 2
                && UpdateSources.DefaultSources[0].ManifestUrl == "https://update.samiko.top/sonora/latest.json"
                && UpdateSources.DefaultSources[1].ManifestUrl == "https://github.com/Toevev/Sonora/releases/latest/download/latest.json"
                && UpdateSources.PerSourceTimeout == TimeSpan.FromSeconds(5)
                && UpdateSources.DownloadResponseHeadersTimeout == TimeSpan.FromSeconds(10)
                && UpdateSources.DownloadReadIdleTimeout == TimeSpan.FromSeconds(15)
                && UpdateSources.SilentCheckDelay == TimeSpan.FromSeconds(20),
                $"primary={UpdateSources.DefaultSources[0].ManifestUrl}, headersTimeout={UpdateSources.DownloadResponseHeadersTimeout.TotalSeconds}s, idleTimeout={UpdateSources.DownloadReadIdleTimeout.TotalSeconds}s");

            // 7.2 System.Version 版本号解析与比对
            var versionChecks =
                UpdateService.IsNewerVersion("26.12.1", "26.12.2")
                && UpdateService.IsNewerVersion("26.12.1", "v26.12.2")
                && !UpdateService.IsNewerVersion("26.12.1", "26.12.1")
                && !UpdateService.IsNewerVersion("26.12.1", "26.12.1.0")
                && UpdateService.CompareVersions("26.12.1", "26.12.1.0") == 0
                && !UpdateService.IsNewerVersion("26.12.2", "26.12.1")
                && !UpdateService.TryParseVersion("invalid-version", out _);
            Check("System.Version 版本比对与前缀/四段归一化正确", versionChecks);

            // 构造内存测试更新包 zip
            var sampleZipPath = Path.Combine(updateTempDir, "sample-package.zip");
            using (var zip = ZipFile.Open(sampleZipPath, ZipArchiveMode.Create))
            {
                var exeEntry = zip.CreateEntry("Sonora.exe");
                using (var entryWriter = new StreamWriter(exeEntry.Open(), Encoding.UTF8))
                {
                    entryWriter.Write("MOCK-SONORA-EXE-26.12.2");
                }

                var readmeEntry = zip.CreateEntry("README.txt");
                using (var readmeWriter = new StreamWriter(readmeEntry.Open(), Encoding.UTF8))
                {
                    readmeWriter.Write("Sonora release payload");
                }
            }

            var validZipBytes = File.ReadAllBytes(sampleZipPath);
            var validZipSha256 = UpdateService.ComputeSha256Hex(new MemoryStream(validZipBytes));

            var validManifestJson = $$"""
                {
                  "version": "26.12.2",
                  "pub_date": "2026-12-10T08:00:00+08:00",
                  "min_supported": "26.12.0",
                  "asset_name": "Sonora_win-x64_26.12.2.zip",
                  "sha256": "{{validZipSha256}}",
                  "notes": ["优化自更新体验", "修复已知问题"]
                }
                """;

            var primaryUrl = "https://primary.test/sonora/latest.json";
            var primaryDownloadTemplate = "https://primary.test/sonora/download/v{version}/{asset_name}";
            var fallbackUrl = "https://fallback.test/sonora/latest.json";
            var fallbackDownloadTemplate = "https://fallback.test/sonora/download/v{version}/{asset_name}";
            var testSources = new[]
            {
                new UpdateSourceEndpoint("主源", primaryUrl, primaryDownloadTemplate),
                new UpdateSourceEndpoint("兜底源", fallbackUrl, fallbackDownloadTemplate),
            };

            // 7.3 主源被校园网 HTML 认证页劫持 (200 OK text/html) -> 自动切兜底源成功
            var hijackHandler = new StubHttpMessageHandler(req =>
            {
                var uri = req.RequestUri!.ToString();
                if (uri == primaryUrl)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<html><body>Campus Portal Login</body></html>", Encoding.UTF8, "text/html"),
                    };
                }

                if (uri == fallbackUrl)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(validManifestJson, Encoding.UTF8, "application/json"),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using (var hijackClient = new HttpClient(hijackHandler))
            using (var updateService = new UpdateService(hijackClient, testSources, updateTempDir, "26.12.1", TimeSpan.FromSeconds(2)))
            {
                var checkResult = Task.Run(() => updateService.CheckForUpdatesAsync()).GetAwaiter().GetResult();
                Check(
                    "主源返回 HTML 劫持页时自动切换兜底源解析清单",
                    checkResult.Status == UpdateCheckStatus.UpdateAvailable
                    && checkResult.ResolvedSource?.Name == "兜底源"
                    && checkResult.Manifest?.Version == "26.12.2"
                    && checkResult.Manifest.Sha256 == validZipSha256,
                    $"status={checkResult.Status}, source={checkResult.ResolvedSource?.Name}");
            }

            // 7.4 主源请求超时 -> 自动切换兜底源成功
            var timeoutHandler = new StubHttpMessageHandler(async (req, ct) =>
            {
                var uri = req.RequestUri!.ToString();
                if (uri == primaryUrl)
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
                    return new HttpResponseMessage(HttpStatusCode.OK);
                }

                if (uri == fallbackUrl)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(validManifestJson, Encoding.UTF8, "application/json"),
                    };
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using (var timeoutClient = new HttpClient(timeoutHandler))
            using (var updateService = new UpdateService(timeoutClient, testSources, updateTempDir, "26.12.1", TimeSpan.FromMilliseconds(250)))
            {
                var timeoutResult = Task.Run(() => updateService.CheckForUpdatesAsync()).GetAwaiter().GetResult();
                Check(
                    "主源超时后自动切换兜底源完成探测",
                    timeoutResult.Status == UpdateCheckStatus.UpdateAvailable
                    && timeoutResult.ResolvedSource?.Name == "兜底源",
                    $"status={timeoutResult.Status}, source={timeoutResult.ResolvedSource?.Name}");
            }

            // 7.5 篡改包 / 伪装 200 OK 必须 SHA-256 校验失败并立即删除临时文件
            var corruptedDir = Path.Combine(updateTempDir, "corrupt-check");
            Directory.CreateDirectory(corruptedDir);
            var corruptDownloadHandler = new StubHttpMessageHandler(req =>
            {
                var payload = Encoding.UTF8.GetBytes("<html>Fake 200 OK Portal Page</html>");
                var content = new ByteArrayContent(payload);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                content.Headers.ContentLength = payload.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            });

            using (var corruptClient = new HttpClient(corruptDownloadHandler))
            using (var updateService = new UpdateService(corruptClient, testSources, corruptedDir, "26.12.1", TimeSpan.FromSeconds(2)))
            {
                var manifest = new UpdateManifest
                {
                    Version = "26.12.2",
                    PubDate = "2026-12-10T08:00:00+08:00",
                    MinSupported = "26.12.0",
                    AssetName = "Sonora_win-x64_26.12.2.zip",
                    Sha256 = validZipSha256,
                    Notes = ["test"],
                };

                var downloadResult = Task.Run(() => updateService.DownloadAndVerifyAsync(manifest)).GetAwaiter().GetResult();
                var stagingDir = Path.Combine(corruptedDir, UpdateService.StagingFolderName);
                var tempLeftoverExists = Directory.Exists(stagingDir)
                    && Directory.GetFiles(stagingDir, "*", SearchOption.AllDirectories).Length > 0;

                Check(
                    "SHA-256 不一致时拒绝更新并立即删除临时文件",
                    !downloadResult.Succeeded && downloadResult.HashMismatch && !tempLeftoverExists,
                    $"hashMismatch={downloadResult.HashMismatch}, tempLeftover={tempLeftoverExists}");
            }

            // 7.6 合法包下载、SHA-256 通过、解压到 _update_staging 并生成原子替换脚本
            var validDir = Path.Combine(updateTempDir, "valid-check");
            Directory.CreateDirectory(validDir);
            var validDownloadHandler = new StubHttpMessageHandler(req =>
            {
                var content = new ByteArrayContent(validZipBytes);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
                content.Headers.ContentLength = validZipBytes.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            });

            using (var validClient = new HttpClient(validDownloadHandler))
            using (var updateService = new UpdateService(validClient, testSources, validDir, "26.12.1", TimeSpan.FromSeconds(2)))
            {
                var manifest = new UpdateManifest
                {
                    Version = "26.12.2",
                    PubDate = "2026-12-10T08:00:00+08:00",
                    MinSupported = "26.12.0",
                    AssetName = "Sonora_win-x64_26.12.2.zip",
                    Sha256 = validZipSha256,
                    Notes = ["test"],
                };

                var downloadResult = Task.Run(() => updateService.DownloadAndVerifyAsync(manifest)).GetAwaiter().GetResult();
                var stageResult = downloadResult.Succeeded && downloadResult.PackagePath is not null
                    ? updateService.StageAndPrepareScript(downloadResult.PackagePath, currentProcessId: 99999)
                    : new UpdateStageResult(false, null, null, "download failed");

                var scriptText = stageResult.Succeeded && stageResult.ScriptPath is not null
                    ? File.ReadAllText(stageResult.ScriptPath, Encoding.UTF8)
                    : string.Empty;
                var stagedExeExists = File.Exists(Path.Combine(validDir, UpdateService.StagingFolderName, "payload", "Sonora.exe"));

                var scriptValid = stageResult.Succeeded
                                  && stagedExeExists
                                  && scriptText.Contains("AddSeconds(10)", StringComparison.Ordinal)
                                  && scriptText.Contains(".bak", StringComparison.Ordinal)
                                  && scriptText.Contains("Restore-BackupAndRestart", StringComparison.Ordinal)
                                  && scriptText.Contains("config.json", StringComparison.Ordinal)
                                  && scriptText.Contains("Reports", StringComparison.Ordinal)
                                  && scriptText.Contains("Remove-Item -LiteralPath $StagingDir", StringComparison.Ordinal);

                Check(
                    "更新包校验解压与原子替换脚本生成正确",
                    downloadResult.Succeeded && scriptValid,
                    $"downloaded={downloadResult.Succeeded}, staged={stageResult.Succeeded}, exe={stagedExeExists}");

                // Zip Slip 防护校验
                var evilZipPath = Path.Combine(updateTempDir, "evil-slip.zip");
                using (var evilZip = ZipFile.Open(evilZipPath, ZipArchiveMode.Create))
                {
                    var evilEntry = evilZip.CreateEntry("../../outside.txt");
                    using var writer = new StreamWriter(evilEntry.Open(), Encoding.UTF8);
                    writer.Write("evil");
                }

                var evilStage = updateService.StageAndPrepareScript(evilZipPath, currentProcessId: 99999);
                Check("Zip Slip 路径穿越更新包被安全拦截", !evilStage.Succeeded, evilStage.ErrorMessage);
            }

            // 7.7 早读时段内窗口检测与非打扰保护
            var busyConfig = new AppConfig();
            using var busySchedule = new ScheduleService(
                busyConfig,
                () => false,
                dispatcher: null,
                nowProvider: () => new DateTime(2026, 12, 7, 6, 45, 0),
                subscribeSystemEvents: false);
            var inWindow = busySchedule.IsInActiveScheduleWindow;
            var outsideWindow = !busySchedule.IsInScheduleWindowAt(new DateTime(2026, 12, 7, 10, 0, 0));
            Check("早读定时窗口状态判断正确（用于更新静默防打扰）", inWindow && outsideWindow, $"in={inWindow}, out={outsideWindow}");

            // 7.8 download_urls JSON 解析、非 HTTPS 过滤、text/html 拦截与多源自动回退
            var acceleratedManifestJson = $$"""
                {
                  "version": "26.12.3",
                  "pub_date": "2026-12-10T08:00:00+08:00",
                  "min_supported": "26.12.0",
                  "asset_name": "Sonora_win-x64_26.12.3.zip",
                  "sha256": "{{validZipSha256}}",
                  "notes": ["多节点加速"],
                  "download_urls": [
                    "https://mirror1.test/Sonora_win-x64_26.12.3.zip",
                    "http://insecure.test/Sonora_win-x64_26.12.3.zip",
                    "not-a-valid-uri",
                    "https://mirror2.test/Sonora_win-x64_26.12.3.zip",
                    "https://mirror1.test/Sonora_win-x64_26.12.3.zip"
                  ]
                }
                """;
            var parsedAccelManifest = System.Text.Json.JsonSerializer.Deserialize<UpdateManifest>(acceleratedManifestJson);
            var parsedLegacyManifest = System.Text.Json.JsonSerializer.Deserialize<UpdateManifest>(validManifestJson);
            var candidateQueue = parsedAccelManifest is not null
                ? UpdateService.BuildDownloadCandidateUrls(parsedAccelManifest, testSources)
                : Array.Empty<string>();

            var queueOrderValid =
                parsedAccelManifest?.DownloadUrls is { Count: 5 }
                && parsedLegacyManifest is not null
                && parsedLegacyManifest.DownloadUrls is null
                && candidateQueue.Count == 4
                && candidateQueue[0] == "https://mirror1.test/Sonora_win-x64_26.12.3.zip"
                && candidateQueue[1] == "https://mirror2.test/Sonora_win-x64_26.12.3.zip"
                && candidateQueue[2] == "https://primary.test/sonora/download/v26.12.3/Sonora_win-x64_26.12.3.zip"
                && candidateQueue[3] == "https://fallback.test/sonora/download/v26.12.3/Sonora_win-x64_26.12.3.zip";
            Check(
                "download_urls 解析、非 HTTPS 过滤、去重与旧清单兼容正确",
                queueOrderValid,
                $"queue={string.Join(" -> ", candidateQueue)}");

            var failoverDir = Path.Combine(updateTempDir, "failover-check");
            Directory.CreateDirectory(failoverDir);
            var visitedDownloadUrls = new List<string>();
            var reportedNodes = new List<string>();

            var failoverHandler = new StubHttpMessageHandler(req =>
            {
                var uri = req.RequestUri!.ToString();
                visitedDownloadUrls.Add(uri);

                if (uri.StartsWith("https://mirror1.test/", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("<html><body>Mirror Blocked Or Campus Portal</body></html>", Encoding.UTF8, "text/html"),
                    };
                }

                if (uri.StartsWith("https://mirror2.test/", StringComparison.OrdinalIgnoreCase))
                {
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                }

                var zipContent = new ByteArrayContent(validZipBytes);
                zipContent.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
                zipContent.Headers.ContentLength = validZipBytes.Length;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = zipContent };
            });

            using (var failoverClient = new HttpClient(failoverHandler))
            using (var updateService = new UpdateService(failoverClient, testSources, failoverDir, "26.12.2", TimeSpan.FromSeconds(2)))
            {
                var syncProgress = new SynchronousProgress<UpdateDownloadProgress>(p =>
                {
                    if (!string.IsNullOrWhiteSpace(p.SourceName))
                    {
                        reportedNodes.Add(p.SourceName);
                    }
                });

                var failoverResult = Task.Run(() => updateService.DownloadAndVerifyAsync(
                    parsedAccelManifest!,
                    preferredSource: null,
                    progress: syncProgress)).GetAwaiter().GetResult();

                var leftoverDownloadFiles = Directory.Exists(Path.Combine(failoverDir, UpdateService.StagingFolderName))
                    ? Directory.GetFiles(Path.Combine(failoverDir, UpdateService.StagingFolderName), "*.download", SearchOption.AllDirectories).Length
                    : 0;

                Check(
                    "下载队列支持 text/html 劫持拦截并自动回退至可用源",
                    failoverResult.Succeeded
                    && failoverResult.UsedDownloadUrl == "https://primary.test/sonora/download/v26.12.3/Sonora_win-x64_26.12.3.zip"
                    && visitedDownloadUrls.Count == 3
                    && visitedDownloadUrls[0].StartsWith("https://mirror1.test/", StringComparison.OrdinalIgnoreCase)
                    && visitedDownloadUrls[1].StartsWith("https://mirror2.test/", StringComparison.OrdinalIgnoreCase)
                    && visitedDownloadUrls[2].StartsWith("https://primary.test/", StringComparison.OrdinalIgnoreCase)
                    && reportedNodes.Contains("mirror1.test")
                    && reportedNodes.Contains("primary.test")
                    && leftoverDownloadFiles == 0,
                    $"used={failoverResult.UsedDownloadUrl}, visited={visitedDownloadUrls.Count}");
            }
        }
        catch (Exception ex)
        {
            Fail("自更新服务与 SHA-256 校验", ex.Message);
        }
        finally
        {
            try
            {
                if (Directory.Exists(updateTempDir))
                {
                    Directory.Delete(updateTempDir, recursive: true);
                }
            }
            catch
            {
                // ignore
            }
        }

        // ---------------------------------------------------------------
        // 汇总
        // ---------------------------------------------------------------
        report.AppendLine();
        report.AppendLine($"结果：失败 {failures} 项，跳过 {skipped} 项");

        try
        {
            File.WriteAllText(logPath, report.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            // 日志写不出来时至少让进程退出码反映失败
        }

        return failures == 0 ? 0 : 1;
    }

    private sealed class NoopWindowModeController : IWindowModeController
    {
        public bool IsMiniMode { get; private set; }

        public int ShowSessionSummaryCallCount { get; private set; }

        public SessionReport? LastSummaryReport { get; private set; }

        public bool LastSummaryIsPreview { get; private set; }

        public void EnterMiniMode() => IsMiniMode = true;

        public void ExitMiniMode() => IsMiniMode = false;

        public void ShowMainWindow() => IsMiniMode = false;

        public void HideToTray() => IsMiniMode = false;

        public void ShowSessionSummary(SessionReport report, bool isPreview = false)
        {
            ShowSessionSummaryCallCount++;
            LastSummaryReport = report;
            LastSummaryIsPreview = isPreview;
        }

        public void RequestExit()
        {
        }
    }

    private sealed class NoopShellService : IShellService
    {
        public string? LastRevealedPath { get; private set; }

        public string? LastOpenedDirectory { get; private set; }

        public string? LastCopiedText { get; private set; }

        public string? LastOpenedUrl { get; private set; }

        public bool RevealInExplorer(string filePath, out string? errorMessage)
        {
            LastRevealedPath = filePath;
            errorMessage = null;
            return true;
        }

        public bool OpenDirectory(string directoryPath, out string? errorMessage)
        {
            LastOpenedDirectory = directoryPath;
            errorMessage = null;
            return true;
        }

        public bool CopyTextToClipboard(string text, out string? errorMessage)
        {
            LastCopiedText = text;
            errorMessage = null;
            return true;
        }

        public bool OpenUrl(string url, out string? errorMessage)
        {
            LastOpenedUrl = url;
            errorMessage = null;
            return true;
        }
    }

    private sealed class BindingErrorCollector(List<string> sink) : TraceListener
    {
        public override void Write(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                sink.Add(message.Trim());
            }
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                sink.Add(message.Trim());
            }
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> syncHandler)
        {
            _handler = (req, _) => Task.FromResult(syncHandler(req));
        }

        public StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> asyncHandler)
        {
            _handler = asyncHandler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => _handler(request, cancellationToken);
    }

    private sealed class SynchronousProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }
}
