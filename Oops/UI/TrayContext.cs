using System.Drawing;
using System.Windows.Forms;
using Oops.Core;
using Oops.Settings;

namespace Oops.UI;

/// <summary>
/// Контекст приложения: иконка в трее, меню, владелец главных событий.
/// </summary>
public sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly App _app;
    private ToolStripMenuItem _miUpdate = new();

    /// <summary>
    /// Как часто проверять обновления в фоне. Раньше проверка шла только при
    /// запуске программы — а oops живёт в трее неделями без перезапуска, и о
    /// новой версии человек не узнавал, пока не нажмёт «Проверить» сам.
    /// Шесть часов: новая версия находится в тот же день, а GitHub при этом
    /// спрашивают четыре раза в сутки — до лимита анонимного API (60 в час)
    /// далеко.
    /// </summary>
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);

    /// <summary>
    /// Раз в час смотрим, не пора ли проверить. Сам тик ничего не стоит: в сеть
    /// идём, только если с прошлой проверки прошло <see cref="UpdateCheckInterval"/>.
    /// Таймер WinForms — тик приходит в UI-поток, туда же, где живут окна.
    /// </summary>
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 60 * 60 * 1000 };

    /// <summary>Идёт проверка — вторую поверх не запускаем (таймер + пункт меню).</summary>
    private bool _checkingUpdates;

    /// <summary>
    /// Найденное фоновой проверкой обновление, которое ещё не поставили. Пункт
    /// меню тогда превращается в «Установить обновление X» — уведомление можно
    /// пропустить, а меню остаётся.
    /// </summary>
    private ReleaseInfo? _pendingRelease;

    /// <summary>О какой версии уже сказали уведомлением — не повторяем каждые шесть часов.</summary>
    private Version? _announcedVersion;

    private ToolStripMenuItem _miPause = new();
    private ToolStripMenuItem _miEnabled = new();
    private ToolStripMenuItem _miResume = new();

    /// <summary>
    /// Срабатывает, когда пауза кончилась сама: вернуть пункт меню и подсказку.
    /// Сама программа к этому моменту уже работает — App смотрит на время, а
    /// не на этот таймер.
    /// </summary>
    private readonly System.Windows.Forms.Timer _pauseTimer = new();

    private static readonly int[] PauseMinutes = { 15, 60, 180 };

    public TrayContext(App app)
    {
        _app = app;

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "oops",
            Visible = true,
        };
        BuildMenu();
        _icon.DoubleClick += (_, _) => ShowSettings();
        _icon.BalloonTipClicked += (_, _) =>
        {
            var onClick = _balloonClicked;
            _balloonClicked = null;
            onClick?.Invoke();
        };

        // Готовый текст, которому некуда деться: окно сменили, пока он считался.
        // Окно посреди чужой печати открывать нельзя, поэтому уведомление, а сам
        // текст — по клику, с кнопкой «Скопировать».
        // Уведомление легко пропустить (а «Не беспокоить» его и не покажет),
        // поэтому текст ждёт ещё и в меню, пока его не откроют.
        _app.TextNotInserted += (_, text) =>
        {
            _notInserted = text;
            _miNotInserted.Visible = true;
            ShowBalloon(L10n.T("notInserted.title"), L10n.T("notInserted.body"), ShowNotInserted);
        };

        // Хоткей перевода без скачанных моделей обязан сказать об этом, а не
        // промолчать: молчащий хоткей неотличим от сломанной программы — на
        // этом мы уже обжигались с проверкой сочетаний.
        _app.TranslationModelsMissing += (_, _) => Notice.Info(null,
            L10n.T("translate.models.title"),
            L10n.T("translate.models.body", ModelCatalog.TranslationMegabytes),
            L10n.T("translate.models.hint"));

        // Признак записи нужен видимый: подсказку у иконки в трее видно только
        // под курсором, а во время диктовки мышь в другом месте. Плашка внизу
        // экрана показывает состояние и живую расшифровку, подсказка в трее
        // остаётся как второй признак.
        _app.VoiceRecordingChanged += (_, recording) =>
        {
            _icon.Text = recording ? L10n.T("tray.recording") : IdleTooltip();
            if (recording) VoiceOverlay.Listening();
        };
        _app.VoicePartial += (_, text) => VoiceOverlay.Partial(text);
        _app.VoiceRecognising += (_, _) => VoiceOverlay.Recognising();
        _app.VoiceFinished += (_, _) => VoiceOverlay.HidePanel();

        // Диалог замены открывает трей, а не App: App не знает про окна, и
        // это единственное, что удерживает его от превращения в UI-класс.
        _app.ReplaceRequested += (_, selection) =>
        {
            _app.HotkeysSuspended = true;
            try { _app.ApplyReplacement(ReplaceForm.Ask(selection)); }
            finally { _app.HotkeysSuspended = false; }
        };

        // Список сниппетов — тоже окно, значит тоже здесь. Пока он открыт,
        // сниппеты не раскрываются: сокращение, набранное в поиске, иначе
        // превратилось бы в текст прямо в поле поиска.
        _app.SnippetPickerRequested += (_, _) =>
        {
            var snippets = _app.Settings.Snippets
                .Where(x => SnippetMatcher.IsValidTrigger(x.Trigger) && x.Text.Length > 0)
                .ToList();
            if (snippets.Count == 0)
            {
                Notice.Info(null, L10n.T("picker.empty.title"),
                    L10n.T("picker.empty.body"), L10n.T("picker.empty.hint"));
                return;
            }
            _app.SnippetsSuspended = true;
            try { _app.InsertSnippet(SnippetPickerForm.Pick(snippets)); }
            finally { _app.SnippetsSuspended = false; }
        };

        _app.ReplaceNeedsSelection += (_, _) => Notice.Info(null,
            L10n.T("replace.noSelection.title"),
            L10n.T("replace.noSelection.body"),
            L10n.T("replace.noSelection.hint"));

        _app.VoiceModelMissing += (_, _) => Notice.Info(null,
            L10n.T("voice.models.title"),
            L10n.T("voice.models.body", ModelCatalog.VoiceMegabytes),
            L10n.T("voice.models.hint"));

        _app.VoiceFailed += (_, ex) => Notice.Error(null,
            L10n.T("voice.failed.title"),
            L10n.T("voice.failed.body"),
            L10n.T("voice.failed.hint"),
            ex.ToString(), reportContext: "Ошибка голосового ввода");

        _app.TranslationFailed += (_, ex) => Notice.Error(null,
            L10n.T("translate.failed.title"),
            L10n.T("translate.failed.body"),
            L10n.T("translate.failed.hint"),
            ex.ToString(), reportContext: "Ошибка перевода");

        _app.SelectionTooLarge += (_, n) => Notice.Warn(null,
            L10n.T("selection.toobig.title"),
            L10n.T("selection.toobig.body", n, App.MaxSelectionLength),
            L10n.T("selection.toobig.hint"));

        _ = ScheduleStartupUpdateCheckAsync();
        _updateTimer.Tick += async (_, _) => await CheckForUpdatesIfDueAsync();
        _updateTimer.Start();

        _pauseTimer.Tick += (_, _) => { _pauseTimer.Stop(); RefreshPauseState(); };
        _ = WarnAboutRivalSwitchersAsync();
    }

    /// <summary>
    /// Собирает меню заново. Вызывается при старте и после смены языка: тексты
    /// пунктов сидят в уже созданных ToolStripMenuItem, менять их по одному
    /// пришлось бы вручную и с риском что-нибудь забыть.
    /// </summary>
    private void BuildMenu()
    {
        var menu = new ContextMenuStrip();

        // Состояние — цветной точкой, а не галочкой: галочка у «Включено»
        // читается как «нажми, чтобы включить», а точка сразу отвечает на
        // вопрос «работает ли программа». Клик переключает.
        _miEnabled = new ToolStripMenuItem();
        _miEnabled.Click += (_, _) =>
        {
            _app.Settings.Enabled = !_app.Settings.Enabled;
            if (!_app.Settings.Enabled) _app.DiscardVoice();
            _app.Settings.Save();
            RefreshEnabledState();
        };

        // Пауза — подменю с длительностью; на паузе вместо него виден один
        // пункт «Возобновить». Оба живут в меню всегда и переключаются
        // видимостью: пересобирать меню из обработчика его же пункта нельзя,
        // оно ещё не закрылось.
        _miPause = new ToolStripMenuItem(L10n.T("tray.pause"));
        foreach (var minutes in PauseMinutes)
        {
            var item = new ToolStripMenuItem(L10n.T($"tray.pause.{minutes}"));
            item.Click += (_, _) => Pause(TimeSpan.FromMinutes(minutes));
            _miPause.DropDownItems.Add(item);
        }
        _miResume = new ToolStripMenuItem();
        _miResume.Click += (_, _) => { _app.Resume(); RefreshPauseState(); };

        _miNotInserted = new ToolStripMenuItem(L10n.T("tray.notInserted")) { Visible = _notInserted != null };
        _miNotInserted.Click += (_, _) => ShowNotInserted();

        var miSettings = new ToolStripMenuItem(L10n.T("tray.settings"));
        miSettings.Click += (_, _) => ShowSettings();

        var miSnippets = new ToolStripMenuItem(L10n.T("tray.snippets"));
        miSnippets.Click += (_, _) => ShowSnippets();

        _miUpdate = new ToolStripMenuItem();
        _miUpdate.Click += async (_, _) =>
        {
            if (_pendingRelease != null) OfferUpdate(_pendingRelease);
            else await CheckForUpdatesAsync(silent: false);
        };
        // Меню пересобирается при смене языка — текст пункта берём из
        // состояния, а не из умолчания, иначе найденное обновление «забылось» бы.
        RefreshUpdateItem();

        var miFeedback = new ToolStripMenuItem(L10n.T("tray.feedback"));
        miFeedback.Click += (_, _) => FeedbackForm.ShowDialogFor();

        var miNews = new ToolStripMenuItem(L10n.T("tray.news"));
        miNews.Click += (_, _) => WhatsNewForm.ShowAll(_app.Settings);

        var miAbout = new ToolStripMenuItem(L10n.T("tray.about"));
        miAbout.Click += (_, _) => Notice.Info(null,
            $"oops {UpdateService.CurrentVersion}",
            L10n.T("about.body"), L10n.T("about.hint"));

        var miExit = new ToolStripMenuItem(L10n.T("tray.exit"));
        miExit.Click += (_, _) => ExitThread();

        menu.Items.AddRange(new ToolStripItem[]
        {
            _miEnabled,
            _miPause,
            _miResume,
            _miNotInserted,
            new ToolStripSeparator(),
            miSnippets,
            miSettings,
            new ToolStripSeparator(),
            _miUpdate,
            miNews,
            miFeedback,
            miAbout,
            new ToolStripSeparator(),
            miExit,
        });
        Theme.ApplyMenuChrome(menu);
        RefreshPauseState();

        _icon.ContextMenuStrip?.Dispose();
        _icon.ContextMenuStrip = menu;
    }

    /// <summary>
    /// Берёт иконку из ресурсов сборки. Именно из сборки, а не из файла рядом с
    /// exe: при single-file публикации и установке отдельного файла на месте нет,
    /// и в трее оставалась системная заглушка.
    /// Размер запрашиваем под текущий DPI, иначе Windows масштабирует не ту грань.
    /// </summary>
    private static System.Drawing.Icon LoadIcon()
    {
        try
        {
            using var stream = typeof(TrayContext).Assembly
                .GetManifestResourceStream("Oops.Resources.icon.ico");
            if (stream != null)
                return new System.Drawing.Icon(stream, SystemInformation.SmallIconSize);
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }

    private void ShowSettings()
    {
        // Хоткеи на время настроек выключаем: иначе диалог записи невозможно
        // использовать — нажатие текущего хоткея перехватил бы хук.
        _app.HotkeysSuspended = true;
        // Хоткей диктовки тоже молчит, остановить её было бы нечем.
        _app.DiscardVoice();
        try
        {
            using var form = new SettingsForm(_app.Settings,
                onLanguageChanged: BuildMenu,
                onThemeChanged: BuildMenu);
            if (form.ShowDialog() == DialogResult.OK)
            {
                // Автозапуск форма записывает в реестр сама: держать его копию в
                // settings.json нельзя — она затирала галочку, поставленную в
                // инсталляторе, при первом же сохранении настроек.
                var error = _app.Settings.Save();
                _app.ApplySettings();

                if (error != null)
                    Notice.Error(null, L10n.T("save.failed.title"),
                        L10n.T("save.failed.body"),
                        L10n.T("save.failed.hint", AppSettings.Location),
                        error, reportContext: "Не удалось сохранить настройки");
            }
        }
        finally
        {
            _app.HotkeysSuspended = false;
        }
    }

    private void ShowSnippets()
    {
        // Пока окно открыто, сниппеты не раскрываются — иначе сокращение в поле
        // «сокращение» тут же заменилось бы текстом. Хоткеи работают: раскладку
        // в этих полях путают так же, как везде.
        _app.SnippetsSuspended = true;
        try
        {
            if (!SnippetsForm.Edit(_app.Settings)) return;
            var error = _app.Settings.Save();
            _app.ApplySettings();

            if (error != null)
                Notice.Error(null, L10n.T("save.failed.title"),
                    L10n.T("save.failed.body"),
                    L10n.T("save.failed.hint", AppSettings.Location),
                    error, reportContext: "Не удалось сохранить сниппеты");
        }
        finally
        {
            _app.SnippetsSuspended = false;
        }
    }

    /// <summary>
    /// Фоновая проверка при запуске: не чаще раза в сутки и молча, если новой
    /// версии нет или сеть недоступна.
    /// </summary>
    private async Task ScheduleStartupUpdateCheckAsync()
    {
        // Не лезем в сеть в первые секунды после старта — не мешаем входу в систему.
        await Task.Delay(TimeSpan.FromSeconds(20));
        await CheckForUpdatesIfDueAsync();
    }

    /// <summary>
    /// Фоновая проверка — если включена и подошёл срок. Вызывается при старте
    /// и по часовому таймеру.
    /// </summary>
    private async Task CheckForUpdatesIfDueAsync()
    {
        if (!_app.Settings.AutoCheckUpdates) return;
        if (_pendingRelease != null) return;   // уже нашли, ждём, когда поставят
        if (DateTime.UtcNow - _app.Settings.LastUpdateCheckUtc < UpdateCheckInterval) return;
        await CheckForUpdatesAsync(silent: true);
    }

    /// <summary>
    /// Фоновая проверка нашла новую версию. Модальное окно здесь НЕЛЬЗЯ: оно
    /// выскочило бы посреди печати и утащило фокус из поля ввода — ровно того,
    /// ради чего программа существует. Поэтому уведомление Windows, которое
    /// фокус не трогает, и пункт меню, который не пропадёт, если уведомление
    /// пропустили.
    /// </summary>
    private void AnnounceUpdate(ReleaseInfo release)
    {
        _pendingRelease = release;
        RefreshUpdateItem();
        _icon.Text = IdleTooltip();

        if (_announcedVersion == release.Version) return;
        _announcedVersion = release.Version;
        ShowBalloon(L10n.T("update.available.title", release.Version.ToString(3)),
            L10n.T("update.available.body"), () => OfferUpdate(release));
    }

    private void OfferUpdate(ReleaseInfo release)
    {
        using var dlg = new UpdateDialog(release);
        // OK — инсталлятор запущен, и ему надо освободить файлы.
        if (dlg.ShowDialog() == DialogResult.OK) ExitThread();
    }

    /// <summary>
    /// Уведомление и то, что сделает клик по нему. Событие клика у иконки одно
    /// на все уведомления, поэтому действие запоминаем вместе с показом.
    /// </summary>
    private void ShowBalloon(string title, string body, Action onClick)
    {
        _balloonClicked = onClick;
        _icon.ShowBalloonTip(10_000, title, body, ToolTipIcon.Info);
    }

    private Action? _balloonClicked;

    /// <summary>Последний ненапечатанный текст. Живёт только в памяти.</summary>
    private string? _notInserted;
    private ToolStripMenuItem _miNotInserted = new();

    private void ShowNotInserted()
    {
        if (_notInserted is not { } text) return;
        _notInserted = null;
        _miNotInserted.Visible = false;
        Notice.Info(null, L10n.T("notInserted.title"), L10n.T("notInserted.window"), details: text);
    }

    /// <summary>
    /// Подсказка у иконки, когда ничего не пишется: о найденном обновлении она
    /// напоминает, пока его не поставили. Конец диктовки возвращает именно её,
    /// а не голое «oops», иначе напоминание пропадало бы после первой фразы.
    /// </summary>
    private string IdleTooltip() =>
        _app.IsPaused ? L10n.T("tray.paused.tooltip", PauseEndText())
        : _pendingRelease != null ? L10n.T("update.available.tooltip", _pendingRelease.Version.ToString(3))
        : "oops";

    private string PauseEndText() => _app.PausedUntilUtc.ToLocalTime().ToString("HH:mm");

    private void Pause(TimeSpan duration)
    {
        _app.PauseFor(duration);
        _pauseTimer.Stop();
        // Тик по окончании паузы. Секунда сверху — чтобы проснуться уже ПОСЛЕ
        // конца, а не за миг до него: иначе меню осталось бы «на паузе».
        _pauseTimer.Interval = (int)Math.Min(int.MaxValue, (duration + TimeSpan.FromSeconds(1)).TotalMilliseconds);
        _pauseTimer.Start();
        RefreshPauseState();
    }

    /// <summary>Привести меню и подсказку к тому, на паузе программа или нет.</summary>
    /// <summary>
    /// Точка у первого пункта: зелёная — работает, жёлтая — на паузе, серая —
    /// выключено. Пауза тоже здесь: программа на паузе не работает, и зелёная
    /// точка при ней была бы неправдой.
    /// </summary>
    private void RefreshEnabledState()
    {
        bool on = _app.Settings.Enabled;
        _miEnabled.Text = L10n.T(on ? "tray.state.on" : "tray.state.off");
        var color = !on ? Theme.TextMuted
            : _app.IsPaused ? Theme.Warning
            : StateOn;
        _miEnabled.Image?.Dispose();
        _miEnabled.Image = Dot(color);
    }

    private static readonly Color StateOn = Color.FromArgb(0x22, 0xB5, 0x5A);

    private static Bitmap Dot(Color color)
    {
        int size = Theme.Px(16), d = Theme.Px(8);
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, (size - d) / 2f, (size - d) / 2f, d, d);
        return bmp;
    }

    private void RefreshPauseState()
    {
        RefreshEnabledState();
        bool paused = _app.IsPaused;
        _miPause.Visible = !paused;
        _miResume.Visible = paused;
        if (paused) _miResume.Text = L10n.T("tray.resume", PauseEndText());
        else _pauseTimer.Stop();
        _icon.Text = IdleTooltip();
    }

    /// <summary>
    /// Предупредить о соседнем переключателе раскладки — один раз на каждый.
    /// Через несколько секунд после старта и не в UI-потоке: перебор процессов
    /// с чтением ресурсов не должен ни задерживать вход в систему, ни подвешивать
    /// трей.
    /// </summary>
    private async Task WarnAboutRivalSwitchersAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        IReadOnlyList<string> running;
        try { running = await Task.Run(RivalSwitchers.FindRunning); }
        catch (Exception ex) { Log.Write("проверка соседних переключателей: " + ex.Message); return; }

        foreach (var name in running)
        {
            Log.Write("рядом работает переключатель: " + name);
            if (_app.Settings.RivalsWarned.Contains(name)) continue;

            _app.Settings.RivalsWarned.Add(name);
            _app.Settings.Save();
            Notice.Warn(null,
                L10n.T("rival.title", name),
                L10n.T("rival.body", name),
                L10n.T("rival.hint", name));
        }
    }

    private void RefreshUpdateItem()
    {
        _miUpdate.Text = _pendingRelease != null
            ? L10n.T("tray.update.install", _pendingRelease.Version.ToString(3))
            : L10n.T("tray.update");
    }

    /// <summary>
    /// Проверяет обновления. В тихом режиме молчит, если обновлений нет или
    /// запрос не удался; в явном — сообщает результат в любом случае.
    /// </summary>
    private async Task CheckForUpdatesAsync(bool silent)
    {
        if (_checkingUpdates) return;
        _checkingUpdates = true;
        if (!silent) _miUpdate.Enabled = false;
        try
        {
            var check = await UpdateService.FetchLatestAsync();

            _app.Settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _app.Settings.Save();

            if (check.Failed)
            {
                if (!silent)
                    Notice.Warn(null, L10n.T("update.failed.title"),
                        L10n.T("update.failed.body"),
                        L10n.T("update.failed.hint", UpdateService.ReleasesPageUrl));
                return;
            }

            if (check.Unavailable)
            {
                if (!silent)
                    Notice.Warn(null, L10n.T("update.unavailable.title"),
                        L10n.T("update.unavailable.body"),
                        L10n.T("update.unavailable.hint", UpdateService.ReleasesPageUrl));
                return;
            }

            if (check.NoReleases)
            {
                if (!silent)
                    Notice.Info(null, L10n.T("update.none.title"),
                        L10n.T("update.none.body"));
                return;
            }

            var release = check.Release!;
            if (!UpdateService.IsNewer(release))
            {
                if (!silent)
                    Notice.Info(null, L10n.T("update.latest.title"),
                        L10n.T("update.latest.body", UpdateService.CurrentVersion));
                return;
            }

            // Сам человек спросил — показываем сразу. Фоновая проверка окно
            // не открывает: она сообщает и ждёт (см. AnnounceUpdate).
            // Релиз без установщика или суммы ещё выкладывается: подождём
            // следующей проверки, поставить его всё равно нельзя.
            if (silent && (release.InstallerUrl == null || release.ChecksumsUrl == null)) return;
            if (silent) AnnounceUpdate(release);
            else OfferUpdate(release);
        }
        catch (Exception ex)
        {
            // Проверка обновлений не должна мешать работе приложения.
            if (!silent)
                Notice.Error(null, L10n.T("update.failed.title"),
                    L10n.T("update.error.body"),
                    L10n.T("update.error.hint", UpdateService.ReleasesPageUrl),
                    ex.ToString(), reportContext: "Ошибка проверки обновлений");
        }
        finally
        {
            _checkingUpdates = false;
            if (!silent) _miUpdate.Enabled = true;
        }
    }

    protected override void ExitThreadCore()
    {
        VoiceOverlay.Shutdown();
        _updateTimer.Stop();
        _updateTimer.Dispose();
        _pauseTimer.Stop();
        _pauseTimer.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _app.Dispose();
        base.ExitThreadCore();
    }
}
