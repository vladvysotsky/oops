using System.Runtime.InteropServices;
using System.Windows.Forms;
using Oops.Core;
using Oops.Hooks;
using Oops.Settings;

namespace Oops;

/// <summary>
/// Главный координатор.
///
/// Модель работы — «расширяющаяся область», без единой догадки и БЕЗ буфера обмена:
///   - приложение ведёт собственную ленту набранных символов (TypingBuffer);
///   - 1-е нажатие хоткея правит последнее слово, 2-е — два последних, 3-е — три…;
///   - каждый шаг это преобразование 1-в-1 чётко очерченного куска;
///   - текст переписывается через Backspace + SendInput(Unicode), clipboard не трогаем вообще.
///
/// Два хоткея с одинаковой логикой области: смена раскладки и смена регистра.
/// Третий — перевод: он области не расширяет (перевод не сохраняет длину и не
/// обратим), а работает одним шагом по всей ленте или выделению.
/// </summary>
public sealed class App : IDisposable
{
    public AppSettings Settings { get; }

    /// <summary>
    /// Пока открыто окно настроек, хоткеи не работают.
    /// Без этого диалог записи невозможно использовать: нажатие текущего хоткея
    /// перехватывалось бы хуком, тот запускал бы чтение выделения, а оно шлёт
    /// Ctrl+C — и диалог записывал бы именно Ctrl+C вместо нажатого сочетания.
    /// </summary>
    /// <summary>
    /// Выставляет UI-поток (открыты настройки), читает поток ввода на каждом
    /// нажатии — поэтому volatile: без него JIT вправе закешировать значение.
    /// </summary>
    public bool HotkeysSuspended
    {
        get => _hotkeysSuspended;
        set => _hotkeysSuspended = value;
    }
    private volatile bool _hotkeysSuspended;

    /// <summary>
    /// Открыт редактор сниппетов: раскрытие выключено, хоткеи — нет. Набрать
    /// сокращение в поле «сокращение» и тут же получить вместо него текст было
    /// бы абсурдом, а вот исправить раскладку там нужно так же, как везде.
    /// Тот же поток и та же причина для volatile, что у HotkeysSuspended.
    /// </summary>
    public bool SnippetsSuspended
    {
        get => _snippetsSuspended;
        set => _snippetsSuspended = value;
    }
    private volatile bool _snippetsSuspended;

    /// <summary>
    /// До какого момента (UTC, в тиках) программа на паузе; 0 — не на паузе.
    ///
    /// Пауза, а не только «Включено»: выключенную программу забывают включить
    /// обратно и потом считают сломанной. Пауза кончается сама. В настройки она
    /// не пишется намеренно — после перезапуска программа просто работает.
    ///
    /// Тики через Interlocked: пишет UI-поток (меню трея), а читает поток ввода
    /// на каждом нажатии.
    /// </summary>
    private long _pausedUntilTicks;

    public bool IsPaused => DateTime.UtcNow.Ticks < Interlocked.Read(ref _pausedUntilTicks);

    public DateTime PausedUntilUtc => new(Interlocked.Read(ref _pausedUntilTicks), DateTimeKind.Utc);

    public void PauseFor(TimeSpan duration)
    {
        Interlocked.Exchange(ref _pausedUntilTicks, (DateTime.UtcNow + duration).Ticks);
        // Идущую диктовку завершаем сразу: на паузе сочетание не слушается, и
        // остановить запись было бы нечем до конца паузы или до потолка длины.
        if (_recorder.IsRecording) StopVoice();
        // Набранное до паузы к тексту после неё отношения не имеет: человек
        // за это время печатал, а мы не смотрели.
        ResetAll();
        Log.Write($"пауза на {duration.TotalMinutes:F0} мин");
    }

    public void Resume()
    {
        Interlocked.Exchange(ref _pausedUntilTicks, 0);
        ResetAll();
        Log.Write("пауза снята");
    }

    /// <summary>
    /// Место, куда предназначен текст: окно и счётчик действий человека.
    ///
    /// Перевод и диктовка считаются секундами, и за это время человек успевает
    /// переключиться в чат или кликнуть в другое поле. Раньше результат
    /// печатался туда, где курсор оказался к концу, — вместе со стиранием, то
    /// есть чужой текст ещё и удалялся.
    /// </summary>
    private readonly record struct Place(IntPtr Window, int Activity);

    /// <summary>
    /// Растёт на каждой клавише (кроме модификаторов и наших хоткеев) и клике:
    /// после них каретка уже может стоять в другом месте того же окна.
    /// </summary>
    private int _activity;

    private void NoteActivity() => Interlocked.Increment(ref _activity);

    private Place Here() => new(GetForegroundWindow(), Volatile.Read(ref _activity));

    /// <summary>
    /// Готовый текст не напечатан: место, куда он предназначался, больше не
    /// активно. Текст отдаём наружу — потерять продиктованное или
    /// переведённое молча не лучше, чем напечатать не туда.
    /// </summary>
    public event EventHandler<string>? TextNotInserted;

    /// <summary>
    /// Идёт чтение выделения. Внутри оно качает сообщения, и второе быстрое
    /// нажатие выполнялось бы посреди первого: текст печатался дважды, а в
    /// худшем случае печаталось прежнее содержимое буфера обмена.
    /// volatile — смотрит и поток ввода, решая, раскрывать ли сниппет.
    /// </summary>
    private volatile bool _readingSelection;

    private string? ReadSelection(IntPtr window)
    {
        if (_readingSelection) return null;
        _readingSelection = true;
        try { return SelectionReader.TryRead(() => StillActive(window)); }
        finally { _readingSelection = false; }
    }

    /// <summary>Когда закончилось последнее преобразование выделения, UTC.</summary>
    private DateTime _selectionDoneUtc;

    private readonly TypingBuffer _buffer = new();
    private readonly ScopeEditor _scope = new();

    private readonly CaseCycle _caseCycle = new();

    /// <summary>
    /// Где каретка осталась после смены регистра выделения. Пока она там же,
    /// следующее нажатие продолжает круг, хотя выделения уже нет.
    /// </summary>
    private Place _casePlace;

    /// <summary>Счётчик действий сразу после последнего нажатия хоткея.</summary>
    private int _stepActivity;
    private readonly LayoutTracker _layoutTracker = new();
    /// <summary>
    /// Поток ввода: в нём живут оба хука и выполняется <see cref="OnKeyDown"/>.
    /// UI-поток ждёт модификаторы, печатает и спит — будь хук в нём, Windows
    /// снимала бы его по таймауту (см. <see cref="HookThread"/>).
    /// </summary>
    private readonly HookThread _inputThread;
    private readonly KeyboardHook _kbHook;
    private readonly MouseHook _mouseHook;
    private readonly ForegroundWatcher _fgWatcher = new();

    private readonly SynchronizationContext _uiContext;

    /// <summary>Перевод уже идёт: повторные нажатия игнорируем.</summary>
    private bool _translating;

    private readonly Recorder _recorder = new();

    /// <summary>Идёт распознавание уже записанного — второе нажатие ждёт.</summary>
    private bool _transcribing;

    /// <summary>Запись включилась (true) или выключилась (false) — трею есть что показать.</summary>
    public event EventHandler<bool>? VoiceRecordingChanged;

    /// <summary>Выделение больше <see cref="MaxSelectionLength"/> — объясняем отказ.</summary>
    public event EventHandler<int>? SelectionTooLarge;

    /// <summary>Промежуточная расшифровка, пока человек ещё говорит.</summary>
    public event EventHandler<string>? VoicePartial;

    /// <summary>Речь закончилась, идёт последний проход распознавания.</summary>
    public event EventHandler? VoiceRecognising;

    /// <summary>Всё закончено — плашку можно убирать.</summary>
    public event EventHandler? VoiceFinished;

    // Потоковое распознавание: пока идёт запись, раз в секунду прогоняем всё
    // записанное с начала фразы и дописываем разницу. Whisper не умеет
    // «продолжать» — он каждый раз распознаёт кусок целиком и может ПЕРЕДУМАТЬ
    // насчёт уже сказанного, поэтому напечатанное сравнивается с новым по
    // общему началу: расходящийся хвост стирается и печатается заново.
    private readonly System.Windows.Forms.Timer _voiceTick = new() { Interval = 1000 };
    private bool _partialBusy;
    private string _voiceTyped = string.Empty;

    /// <summary>Куда идёт текущая диктовка.</summary>
    private Place _voicePlace;

    /// <summary>
    /// Напечатанное начало фразы больше не под кареткой: человек переключился
    /// или кликнул. До конца этой диктовки ничего не стираем и не печатаем.
    /// </summary>
    private bool _voiceDetached;

    /// <summary>Номер диктовки: промежуточный проход прошлой к новой не относится.</summary>
    private int _voiceSession;
    private IVoiceSession? _voice;
    private CancellationTokenSource? _voiceCts;

    /// <summary>Меньше секунды звука распознавать бессмысленно — только шум.</summary>
    private const int MinVoiceBytes = 44 + Recorder.SampleRate * 2;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>
    /// Сторож хука. Windows молча снимает низкоуровневый хук, если обработчик
    /// не ответил за LowLevelHooksTimeout (по умолчанию 300 мс), а обработчик
    /// живёт в UI-потоке — том самом, который мы занимаем ожиданием отпускания
    /// модификаторов и печатью длинного текста. Снаружи это ровно то, на что
    /// жалуется человек: «в какой-то момент перестала работать».
    /// </summary>
    private readonly System.Windows.Forms.Timer _hookWatchdog = new() { Interval = 20_000 };

    /// <summary>Хук пришлось восстанавливать — трею есть о чём сказать в логе.</summary>
    public event EventHandler? HookRevived;

    /// <summary>Окно, в котором лежит выделение, — на время показа диалога замены.</summary>
    private IntPtr _replaceTarget;

    /// <summary>
    /// Нажали хоткей замены при живом выделении: нужно показать диалог.
    /// Текст выделения приходит в аргументе, ответ — через
    /// <see cref="ApplyReplacement"/>.
    /// </summary>
    public event EventHandler<string>? ReplaceRequested;

    /// <summary>Нажали хоткей замены, а ничего не выделено.</summary>
    public event EventHandler? ReplaceNeedsSelection;

    /// <summary>
    /// Нажали хоткей списка сниппетов: показать выбор. Ответ — через
    /// <see cref="InsertSnippet"/>.
    /// </summary>
    public event EventHandler? SnippetPickerRequested;

    /// <summary>Окно, куда вставлять сниппет, — на время показа списка.</summary>
    private IntPtr _snippetTarget;

    /// <summary>Нажали хоткей голосового ввода, а модели на диске нет.</summary>
    public event EventHandler? VoiceModelMissing;

    /// <summary>Микрофон или распознавание отказали.</summary>
    public event EventHandler<Exception>? VoiceFailed;

    /// <summary>Нажали хоткей перевода, а моделей на диске нет.</summary>
    public event EventHandler? TranslationModelsMissing;

    /// <summary>Движок перевода не смог отработать — показать человеку, а не молчать.</summary>
    public event EventHandler<Exception>? TranslationFailed;

    public App(AppSettings settings)
    {
        Settings = settings;
        _uiContext = SynchronizationContext.Current
            ?? throw new InvalidOperationException("App must be created on the UI thread");

        _inputThread = new HookThread("oops input");
        _kbHook = new KeyboardHook(_inputThread);
        _mouseHook = new MouseHook(_inputThread);

        ApplySettings();

        // Потолок записи упёрли — останавливаемся сами и печатаем, что успели.
        // Молча оборвать запись значило бы потерять всё сказанное.
        _recorder.LimitReached += (_, _) => _uiContext.Post(_ => StopVoice(), null);
        _voiceTick.Tick += OnVoiceTick;

        _kbHook.KeyDown += OnKeyDown;
        _mouseHook.Clicked += (_, _) => { NoteActivity(); ResetAll(); };
        _fgWatcher.ForegroundChanged += (_, _) =>
        {
            ResetAll();
            _layoutTracker.Reset();
        };

        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;

        _kbHook.Install();
        _mouseHook.Install();
        _fgWatcher.Install();

        _hookWatchdog.Tick += OnHookWatchdog;
        _hookWatchdog.Start();
        Log.Write("хуки установлены, сторож запущен");
    }

    public void ApplySettings()
    {
        _buffer.IdleTimeout = TimeSpan.FromSeconds(Settings.BufferIdleTimeoutSeconds);
        _scope.ExpandWindow = TimeSpan.FromSeconds(Settings.ExpandWindowSeconds);
        Sender.UseCharByChar(Settings.CharByCharTyping);
        LayoutConverter.SmartWordSelection = Settings.SmartWordSelection;
        RefreshLayoutPair(force: true);
        RebuildSnippets();
        _recorder.MaxDuration = TimeSpan.FromSeconds(Settings.VoiceMaxSeconds);
        VoiceInput.Model = Settings.VoiceModel;
    }

    /// <summary>
    /// Переставляет хук, если система его сняла. Момент выбираем спокойный:
    /// переустановка обнуляет список зажатых клавиш, и сделать это посреди
    /// аккорда значило бы сломать сочетание прямо под пальцами.
    /// </summary>
    private void OnHookWatchdog(object? sender, EventArgs e)
    {
        // Сначала — залипшие клавиши: их отпускание могло не дойти (запрос UAC,
        // смена сеанса, лишний Ctrl от клавиши Pause), и тогда модификатор
        // числится зажатым навсегда, а сочетания молчат.
        var stuck = _kbHook.DropStuckKeys(TimeSpan.FromMinutes(1));
        if (stuck.Count > 0)
            Log.Write("сброшены залипшие клавиши: "
                      + string.Join(", ", stuck.Select(v => Log.KeyName((int)v))));

        if (_kbHook.AnyKeyDown || _translating || _transcribing || _recorder.IsRecording) return;

        try
        {
            if (_kbHook.Revive())
            {
                Log.Write("ХУК БЫЛ СНЯТ СИСТЕМОЙ — восстановлен");
                HookRevived?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            Log.Write("не удалось восстановить хук: " + ex.Message);
        }
    }

    /// <summary>
    /// Компьютер заблокировали — микрофон выключаем: остановить запись с экрана
    /// блокировки нечем. Событие приходит в своём потоке.
    /// </summary>
    private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if (e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock
            or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect
            or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect)
            _uiContext.Post(_ => EndVoice(), null);
    }

    private void ResetAll()
    {
        _buffer.Clear();
        _scope.ResetSession();
    }

    /// <summary>
    /// Выполняется в ПОТОКЕ ВВОДА, а не в UI. Отсюда два правила:
    /// всё, что трогает окна или печатает, уходит в UI-поток через Post; и всё,
    /// что здесь читается и пишется, обязано быть потокобезопасным — лента и
    /// область под своими замками, трекер раскладки тоже.
    /// Отвечать надо быстро: пока этот метод работает, клавиша никуда не ушла.
    /// </summary>
    private void OnKeyDown(object? sender, KeyboardHook.KeyEvent e)
    {
        if (!Settings.Enabled || HotkeysSuspended || IsPaused)
        {
            // Выключенная программа за клавишами не следит — и не пишет их.
            Log.Rarely(!Settings.Enabled ? "нажатия пропускаются: выключено"
                : IsPaused ? "нажатия пропускаются: пауза"
                : "нажатия пропускаются: открыты настройки");
            if (CanMoveCaret(e.VirtualKey)) NoteActivity();
            return;
        }

        Log.Key((int)e.VirtualKey, e.Ctrl, e.Alt, e.Shift, e.Win, e.IsRepeat);

        // Пользователь сам сменил раскладку (Alt+Shift, Win+Space) — дальнейшие
        // нажатия дают другие буквы, наша лента больше не соответствует экрану.
        // Наши собственные переключения после конвертации сюда не попадают.
        if (_layoutTracker.UserChangedLayout())
            ResetAll();

        // Момент нажатия фиксируем здесь, а не внутри RunStep: там мы сперва ждём,
        // пока пользователь отпустит модификаторы, и печатаем текст посимвольно.
        // Окно расширения должно мерить ритм нажатий пользователя, а не нашу
        // собственную задержку, иначе на длинных словах область перестаёт расти.
        var pressedAtUtc = DateTime.UtcNow;

        // Окно — тоже здесь: хоткей относится к тому, что было на экране в
        // момент нажатия, а не к тому, куда человек переключился, пока мы ждали.
        var window = GetForegroundWindow();

        if (Settings.ConvertHotkey.Matches(e.VirtualKey, e.Ctrl, e.Shift, e.Alt, e.Win))
        {
            e.Handled = true;
            // Автоповтор удерживаемой клавиши — не новое нажатие. Без этой проверки
            // одно удержание Ctrl+Win даёт десятки шагов подряд.
            if (e.IsRepeat) return;
            // Пока Alt ещё зажат — гасим активацию строки меню, иначе уедет фокус.
            Sender.CancelMenuActivation();
            Log.Write("  совпало: раскладка");
            _uiContext.Post(_ => RunStep(layout: true, pressedAtUtc, window), null);
            return;
        }

        if (Settings.ChangeCaseHotkey.Matches(e.VirtualKey, e.Ctrl, e.Shift, e.Alt, e.Win))
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            Sender.CancelMenuActivation();
            Log.Write("  совпало: регистр");
            _uiContext.Post(_ => RunStep(layout: false, pressedAtUtc, window), null);
            return;
        }

        if (Settings.TranslateHotkey.Matches(e.VirtualKey, e.Ctrl, e.Shift, e.Alt, e.Win))
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            Sender.CancelMenuActivation();
            Log.Write("  совпало: перевод");
            _uiContext.Post(_ => RunTranslate(window), null);
            return;
        }

        if (Settings.VoiceHotkey.Matches(e.VirtualKey, e.Ctrl, e.Shift, e.Alt, e.Win))
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            Sender.CancelMenuActivation();
            Log.Write("  совпало: голосовой ввод");
            _uiContext.Post(_ => ToggleVoice(window), null);
            return;
        }

        if (Settings.ReplaceHotkey.Matches(e.VirtualKey, e.Ctrl, e.Shift, e.Alt, e.Win))
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            Sender.CancelMenuActivation();
            Log.Write("  совпало: замена");
            _uiContext.Post(_ => RunReplace(window), null);
            return;
        }

        if (Settings.SnippetsHotkey.Matches(e.VirtualKey, e.Ctrl, e.Shift, e.Alt, e.Win))
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            Sender.CancelMenuActivation();
            Log.Write("  совпало: список сниппетов");
            _uiContext.Post(_ => RunSnippetPicker(window), null);
            return;
        }

        // Не хоткей и не модификатор — человек что-то делает в окне сам.
        if (CanMoveCaret(e.VirtualKey)) NoteActivity();

        // Любое сочетание с Ctrl или Alt — это команда приложению (Ctrl+A, Ctrl+Z,
        // Ctrl+V, Ctrl+X…), она может изменить текст как угодно, и наша лента
        // перестаёт отражать экран. Особенно важен Ctrl+A: без сброса лента
        // осталась бы непустой, мы пошли бы в режим области, и первый же Backspace
        // удалил бы всё выделение целиком, а следом напечаталось бы одно слово.
        //
        // Сами модификаторы при этом не сбрасывают: наши хоткеи modifier-only
        // (Ctrl+Win, Alt+Win) срабатывают именно на нажатие модификатора, и сброс
        // по голому Ctrl убил бы их до того, как нажат Win.
        if ((e.Ctrl || e.Alt) && !IsModifierKey(e.VirtualKey))
        {
            ResetAll();
            return;
        }

        // Пробел после сокращения — раскрыть сниппет. Win+Space — системная
        // смена раскладки, её не трогаем.
        if (e.VirtualKey == Keys.Space && !e.Win && !e.IsRepeat && TryExpandSnippet(window))
        {
            e.Handled = true;
            return;
        }

        switch (e.VirtualKey)
        {
            case Keys.Back:
                _buffer.Backspace();
                _scope.ResetSession();
                return;

            // Любая навигация и завершение ввода — мы теряем связь с экраном.
            case Keys.Delete:
            case Keys.Left:
            case Keys.Right:
            case Keys.Home:
            case Keys.End:
            case Keys.Up:
            case Keys.Down:
            case Keys.PageUp:
            case Keys.PageDown:
            case Keys.Enter:
            case Keys.Tab:
            case Keys.Escape:
                ResetAll();
                return;
        }

        if (e.TypedChar.HasValue)
        {
            _buffer.Append(e.TypedChar.Value);
            _scope.ResetSession(); // новый ввод прерывает расширение области
        }
    }

    /// <summary>Громкость, плеер и CapsLock текста и каретки не трогают.</summary>
    private static bool CanMoveCaret(Keys k) =>
        !IsModifierKey(k) && k is not (Keys.CapsLock or Keys.NumLock or Keys.Scroll or Keys.PrintScreen
            or >= Keys.VolumeMute and <= Keys.SelectMedia);

    private static bool IsModifierKey(Keys k) =>
        k is Keys.ControlKey or Keys.LControlKey or Keys.RControlKey
          or Keys.ShiftKey or Keys.LShiftKey or Keys.RShiftKey
          or Keys.Menu or Keys.LMenu or Keys.RMenu
          or Keys.LWin or Keys.RWin;

    /// <summary>
    /// Сниппеты в виде, готовом к поиску. Пересобирает UI-поток (настройки,
    /// смена пары), читает поток ввода на каждом пробеле — поэтому volatile и
    /// подмена целиком, а не правка на месте.
    /// </summary>
    private volatile SnippetMatcher _snippets = SnippetMatcher.Empty;

    private void RebuildSnippets()
        => _snippets = new SnippetMatcher(Settings.Snippets, LayoutConverter.Pair);

    /// <summary>
    /// Поток ввода: не сокращение ли последнее слово. Если да — пробел глотаем,
    /// а стирание и печать отдаём UI-потоку.
    /// </summary>
    private bool TryExpandSnippet(IntPtr window)
    {
        var matcher = _snippets;
        if (matcher.IsEmpty || SnippetsSuspended || _readingSelection) return false;

        var buffer = _buffer.Snapshot();
        var word = SnippetMatcher.LastWord(buffer);
        if (!matcher.TryMatch(word, out var text)) return false;

        // В лог — только факт, без сокращения и без текста: и то и другое
        // набрано человеком.
        Log.Write("сниппет раскрыт");
        _uiContext.Post(_ => ApplySnippet(buffer, word.Length, text, window), null);
        return true;
    }

    /// <summary>
    /// UI-поток: стереть сокращение и напечатать текст вместе с проглоченным пробелом.
    ///
    /// Между пробелом и этим моментом человек мог успеть набрать ещё что-то —
    /// поток ввода от UI-потока теперь не зависит. Тогда сокращение уже не в
    /// конце строки, и стирание пришлось бы на чужие символы. В этом случае
    /// раскрытие отменяется и печатается только сам пробел: потерять сниппет не
    /// страшно, испортить текст — страшно.
    /// </summary>
    private void ApplySnippet(string bufferAtMatch, int triggerLength, string text, IntPtr window)
    {
        if (_buffer.Snapshot() != bufferAtMatch)
        {
            Sender.SendUnicode(" ", window);
            ResetAll();
            return;
        }

        if (Sender.SendBackspaces(triggerLength, window))
            Sender.SendUnicode(text + " ", window);

        // Напечатали не то, что вели в ленте, — она больше не отражает экран.
        ResetAll();
    }

    /// <summary>Список раскладок Windows в прошлый раз — чтобы не перечитывать их на каждое нажатие.</summary>
    private string _layoutSignature = string.Empty;

    /// <summary>
    /// Собрать пару раскладок из установленных в Windows и настроек. Только в
    /// UI-потоке.
    ///
    /// Вызывается перед каждой конвертацией, а не только при старте: раскладку
    /// добавляют и удаляют, не перезапуская программу, и пара должна это
    /// заметить. Само сравнение — строка из нескольких HKL, перечитываются
    /// карты только когда список и правда поменялся.
    /// </summary>
    private void RefreshLayoutPair(bool force = false)
    {
        try
        {
            var signature = SystemLayouts.Signature();
            if (!force && signature == _layoutSignature) return;
            _layoutSignature = signature;

            var pair = LayoutPair.Choose(SystemLayouts.Installed(), Settings.LayoutFirst, Settings.LayoutSecond);
            LayoutConverter.Pair = pair ?? LayoutPair.BuiltIn;
            // Сокращения сравниваются по клавишам пары — новая пара, новые ключи.
            RebuildSnippets();
        }
        catch (Exception ex)
        {
            // Прочитать раскладки не вышло — работаем по встроенной таблице
            // RU↔EN, как раньше, а не молчим.
            LayoutConverter.Pair = LayoutPair.BuiltIn;
            Log.Write("раскладки системы не прочитаны: " + ex.Message);
        }
        Log.Write($"пара раскладок: {LayoutConverter.Pair.First.Language} {LayoutConverter.Pair.First.Id}"
                  + $" ↔ {LayoutConverter.Pair.Second.Language} {LayoutConverter.Pair.Second.Id}");
    }

    private void RunStep(bool layout, DateTime pressedAtUtc, IntPtr window)
    {
        if (_readingSelection) return;
        var before = Here();
        NoteActivity();     // мы сейчас перепишем текст под идущим переводом или диктовкой
        _stepActivity = before.Activity + 1;
        if (layout) RefreshLayoutPair();

        // Ждём, пока пользователь отпустит модификаторы хоткея: иначе зажатый Ctrl
        // превратит наши Backspace в Ctrl+Backspace (удаление слова целиком),
        // а Ctrl+C для чтения выделения уйдёт как Ctrl+Alt+C и не сработает.
        Sender.WaitForModifiersReleased();
        Sender.ReleaseHotkeyModifiers();

        // Если лента не пуста — пользователь только что печатал, работаем по ней.
        // Выделение пробуем только когда лента пуста, и это не компромисс, а
        // следствие: выделить текст можно либо мышью, либо Shift+стрелками, а оба
        // действия ленту очищают. То есть «есть выделение» ⇒ «лента пуста».
        //
        // Порядок важен ещё и потому, что в новом Notepad (UWP) Ctrl+C без выделения
        // копирует всю текущую строку — проба выделения при непустой ленте
        // приняла бы эту строку за выделение и переписала бы её целиком.
        if (!StillActive(window)) { ResetAll(); return; }
        if (_buffer.Length > 0) { ConvertBufferScope(layout, pressedAtUtc, window); return; }

        // Регистр выделения уже меняли, и каретка стоит сразу за текстом. Читать
        // выделение здесь нельзя в любом случае: его нет, а Ctrl+C без выделения
        // во многих редакторах отдаёт всю строку.
        if (!layout && before == _casePlace)
        {
            if (Here() == before with { Activity = before.Activity + 1 }) ContinueCase(window);
            // Нажатие, ждавшее в очереди, выделения тоже не найдёт.
            _selectionDoneUtc = DateTime.UtcNow;
            return;
        }

        // Нажатие, сделанное, пока печаталось предыдущее преобразование
        // выделения, лишнее: выделения уже нет, а многие редакторы на Ctrl+C
        // без выделения отдают всю строку, и она напечаталась бы второй раз.
        if (pressedAtUtc <= _selectionDoneUtc) return;
        TryConvertSelection(layout, window);
        _selectionDoneUtc = DateTime.UtcNow;
    }

    /// <summary>Активно ли ещё окно, в котором нажали хоткей.</summary>
    private static bool StillActive(IntPtr window)
    {
        if (window == IntPtr.Zero || GetForegroundWindow() == window) return true;
        Log.Write("отменено: после нажатия сменилось окно");
        return false;
    }

    /// <summary>
    /// Если в активном окне есть выделение — преобразует его целиком и печатает
    /// поверх (выделение ещё активно, ввод его перетирает). Возвращает false,
    /// если выделения нет и нужно работать с набранным буфером.
    /// </summary>
    /// <summary>
    /// Потолок на размер выделения.
    ///
    /// Взялся из реального случая: человек промахнулся мимо поля ввода, нажал
    /// Ctrl+A — выделив всю страницу — и хоткей раскладки. Несколько тысяч
    /// символов пошли печататься по одному, и остановить это было нечем.
    ///
    /// Две тысячи — это уже страница текста. Набрать столько в чужой раскладке,
    /// не заметив, невозможно: хоткей чинит фразу, а не документ. Отказ
    /// ОБЪЯСНЯЕТСЯ окном — молчание здесь неотличимо от сломанной программы.
    /// </summary>
    public const int MaxSelectionLength = 2000;

    private bool TryConvertSelection(bool layout, IntPtr window)
    {
        var selection = ReadSelection(window);
        if (string.IsNullOrEmpty(selection)) return false;

        if (selection.Length > MaxSelectionLength)
        {
            Log.Write($"выделение отклонено: {selection.Length} символов");
            SelectionTooLarge?.Invoke(this, selection.Length);
            return true;
        }

        string converted;
        KeyboardLayout? target = null;
        // literal: выделение конвертируется целиком, без модели языка. Человек
        // уже показал границу руками, а второго нажатия здесь нет — оно прочтёт
        // то же выделение и примет то же решение.
        if (layout) (converted, target) = LayoutConverter.Convert(selection, literal: true);
        else converted = _caseCycle.Start(selection, DateTime.UtcNow);

        if (converted != selection && Sender.SendUnicode(converted, window))
        {
            SwitchSystemLayout(target);
            if (!layout) RememberCasePlace(window);
        }

        // Мы переписали не то, что вели в ленте — она больше не отражает экран.
        ResetAll();
        return true;
    }

    /// <summary>
    /// Следующий регистр только что переписанного выделения: стираем своё и
    /// печатаем заново. Текст, который вслепую не стереть, не трогаем — его
    /// можно выделить ещё раз, и круг продолжится.
    /// </summary>
    private void ContinueCase(IntPtr window)
    {
        var shown = _caseCycle.Current;
        if (CaseCycle.Rewrite(shown, ScopeEditor.ToggleCase(shown)) == null)
        {
            RememberCasePlace(window);
            return;
        }

        var next = _caseCycle.Next(DateTime.UtcNow);
        if (CaseCycle.Rewrite(shown, next) is { } edit
            && Sender.SendBackspaces(edit.Erase, window)
            && Sender.SendUnicode(edit.Text, window))
            RememberCasePlace(window);
    }

    /// <summary>Наше же нажатие место не меняет, а клик или клавиша, пока мы печатали, — меняет.</summary>
    private void RememberCasePlace(IntPtr window) =>
        _casePlace = new Place(window, _stepActivity);

    /// <summary>Шаг расширяющейся области по набранному тексту.</summary>
    private void ConvertBufferScope(bool layout, DateTime pressedAtUtc, IntPtr window)
    {
        var text = _buffer.Snapshot();
        if (text.Length == 0) return;

        var edit = layout
            ? _scope.NextLayoutStep(text, pressedAtUtc)
            : _scope.NextCaseStep(text, pressedAtUtc);

        if (edit.IsEmpty) return;

        // Если стирание прервали, печатать НЕЛЬЗЯ: стёрта только часть, и текст
        // лёг бы поверх остатка. Лента после этого экрану не соответствует.
        if (!Sender.SendBackspaces(edit.EraseCount, window)) { ResetAll(); return; }
        if (!Sender.SendUnicode(edit.Text, window)) { ResetAll(); return; }

        SwitchSystemLayout(edit.SwitchTo);

        // Лента теперь соответствует тому, что на экране.
        _buffer.Reset(edit.NewBufferContent);
    }

    /// <summary>
    /// Перевод набранного текста или выделения — одним шагом, без расширения
    /// области.
    ///
    /// Расширения здесь нет по существу задачи: перевод не сохраняет длину и
    /// не обратим, второе нажатие переводило бы уже переведённое. Границу
    /// задаёт то же правило, что и везде: есть лента — переводим её, лента
    /// пуста — пробуем выделение.
    ///
    /// Работа идёт в фоновом потоке: первая загрузка модели занимает сотни
    /// миллисекунд, а держать столько UI-поток нельзя — на нём же висит
    /// обработчик хука, и Windows снимает хук по таймауту.
    /// </summary>
    private void RunTranslate(IntPtr window)
    {
        // Второе нажатие, пока идёт перевод, ничего не ускорит, а вот напечатать
        // результат дважды поверх самого себя вполне может.
        if (_translating || _readingSelection) return;

        Sender.WaitForModifiersReleased();
        Sender.ReleaseHotkeyModifiers();
        if (!StillActive(window)) return;

        // Место запоминаем ДО чтения ленты: всё, что человек сделает после,
        // значит, что переведённый кусок уже не там, где был.
        var place = Here();
        var typed = _buffer.Snapshot();
        var source = typed.Length > 0 ? typed : ReadSelection(window);
        if (string.IsNullOrWhiteSpace(source)) return;

        // Стираем ровно столько, сколько сами вели в ленте. Выделение стирать не
        // надо: оно ещё активно, и ввод перетирает его сам.
        int erase = typed.Length;

        if (!Translator.IsReady)
        {
            ResetAll();
            TranslationModelsMissing?.Invoke(this, EventArgs.Empty);
            return;
        }

        _translating = true;
        var text = source!;
        Task.Run(() =>
        {
            try { return (Result: Translator.Translate(text), Error: (Exception?)null); }
            catch (Exception ex) { return (Result: (string?)null, Error: ex); }
        }).ContinueWith(t =>
        {
            var (result, error) = t.Result;
            _uiContext.Post(_ =>
            {
                _translating = false;
                if (error != null || string.IsNullOrEmpty(result))
                {
                    if (error != null) TranslationFailed?.Invoke(this, error);
                    return;
                }
                if (result == text) return;

                Sender.WaitForModifiersReleased();
                if (Here() != place
                    || !Sender.SendBackspaces(erase, place.Window)
                    || !Sender.SendUnicode(result!, place.Window))
                    TextNotInserted?.Invoke(this, result!);
                NoteActivity();     // каретка сдвинулась — идущей диктовке это важно

                // Напечатали не то, что вели в ленте, — она больше не отражает экран.
                ResetAll();
            }, null);
        });
    }

    /// <summary>
    /// Голосовой ввод: нажали — идёт запись, нажали ещё раз — записанное
    /// распознаётся и печатается в активное поле.
    ///
    /// Именно переключатель, а не «держать нажатым»: диктовать фразу, удерживая
    /// три клавиши, невозможно физически, а хук к тому же не отличает удержание
    /// от автоповтора без отдельного учёта.
    /// </summary>
    private void ToggleVoice(IntPtr window)
    {
        if (_readingSelection) return;
        if (_recorder.IsRecording) { StopVoice(window); return; }
        if (_transcribing) return;

        if (!VoiceInput.IsReady(VoiceInput.Model))
        {
            VoiceModelMissing?.Invoke(this, EventArgs.Empty);
            return;
        }

        Sender.WaitForModifiersReleased();
        Sender.ReleaseHotkeyModifiers();

        try
        {
            _voiceTyped = string.Empty;
            _voiceDetached = false;
            _voiceSession++;
            _voicePlace = Here();
            _voiceCts = new CancellationTokenSource();
            _recorder.Start();
            // Языки раскладок — те, на которых человек пишет, а значит, и говорит.
            // Всех установленных, а не пары для исправления: в неё третий язык
            // не входит. Английский — всегда.
            _voice = VoiceInput.StartSession(string.Join(",", SystemLayouts.Languages().Append("en")));
            _voiceTick.Interval = _voice.TickMilliseconds;
            VoiceRecordingChanged?.Invoke(this, true);
            if (Settings.VoiceLiveText) _voiceTick.Start();
        }
        catch (Exception ex)
        {
            VoiceFailed?.Invoke(this, ex);
        }
    }

    /// <summary>
    /// Промежуточный проход, пока человек говорит. Если предыдущий ещё считает —
    /// пропускаем такт: очередь из проходов только отстанет от речи.
    /// </summary>
    private async void OnVoiceTick(object? sender, EventArgs e)
    {
        if (!_recorder.IsRecording || _voice is not { } voice) return;

        // Уже напечатали начало фразы, а человек ушёл в другое окно или поле.
        // Дальше диктовать некуда — заканчиваем сразу, а не через минуту.
        if (_voiceTyped.Length > 0 && Here() != _voicePlace)
        {
            _voiceDetached = true;
            StopVoice();
            return;
        }
        if (_partialBusy) return;

        var wav = _recorder.Snapshot();
        if (wav == null || wav.Length < MinVoiceBytes) return;

        _partialBusy = true;
        int session = _voiceSession;
        try
        {
            var token = _voiceCts?.Token ?? CancellationToken.None;
            var text = await Task.Run(() => voice.PartialAsync(wav, token));
            // Пока считали, запись могли остановить — тогда последнее слово за
            // финальным проходом, а не за этим.
            // Пусто — ещё не расслышали; уже напечатанное это не отменяет.
            if (_recorder.IsRecording && session == _voiceSession
                && !string.IsNullOrWhiteSpace(text) && !ApplyVoiceText(text))
            {
                // Прервали печать: клик, Esc, другое окно.
                _voiceDetached = true;
                StopVoice();
            }
        }
        catch
        {
            // Промежуточный проход не обязан удаваться: финальный всё исправит.
        }
        finally
        {
            _partialBusy = false;
        }
    }

    /// <summary>
    /// Приводит напечатанное к новой расшифровке: общее начало не трогаем,
    /// расходящийся хвост стираем и печатаем заново. Стираем ровно столько,
    /// сколько напечатали сами, и только пока каретка стоит там же, — чужой
    /// текст в поле не страдает. false — печатать некуда или печать прервали.
    /// </summary>
    /// <param name="expected">
    /// Место, где нажали «стоп», — для последнего прохода. null — человек ещё
    /// говорит: пока не напечатано ни буквы, привязываться не к чему, ведь
    /// сначала нажать хоткей, а потом кликнуть в поле — обычный порядок.
    /// </param>
    private bool ApplyVoiceText(string text, Place? expected = null)
    {
        text ??= string.Empty;
        VoicePartial?.Invoke(this, text);
        if (text == _voiceTyped) return true;
        if (_voiceDetached) return false;

        // Место сверяем ПОСЛЕ ожидания: зажатый Alt — это часто как раз
        // Alt+Tab, и окно сменится, пока мы ждём его отпускания.
        Sender.WaitForModifiersReleased();
        var here = Here();
        if (_voiceTyped.Length == 0)
        {
            if (expected != null && here != expected) return false;
            _voicePlace = here;
        }
        else if (here != _voicePlace) return false;

        int common = 0;
        while (common < text.Length && common < _voiceTyped.Length
               && text[common] == _voiceTyped[common]) common++;

        bool done = Sender.SendBackspaces(_voiceTyped.Length - common, _voicePlace.Window)
                    && Sender.SendUnicode(text[common..], _voicePlace.Window);
        // Прервали посередине — сколько осталось на экране, неизвестно. Сказать
        // «напечатано прежнее» нельзя: оно уже стёрто, и пропажу не заметили бы.
        _voiceTyped = done ? text : string.Empty;

        // Каретка сдвинулась — перевод, который ещё считается, обязан это
        // заметить. Своё место двигаем следом, но только если между делом не
        // вмешался человек: тогда оно устарело по-настоящему.
        int activity = Interlocked.Increment(ref _activity);
        if (activity == _voicePlace.Activity + 1) _voicePlace = _voicePlace with { Activity = activity };

        // Напечатали не то, что вели в ленте, — она больше не отражает экран.
        ResetAll();
        return done;
    }

    /// <summary>
    /// Те же слова? Последний проход часто меняет только точку или заглавную.
    /// </summary>
    private static bool SameWords(string a, string b)
    {
        static string Words(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        return Words(a) == Words(b);
    }

    /// <summary>
    /// Заканчивает диктовку, когда остановить её хоткеем уже нельзя: программу
    /// выключили, открыли настройки или заблокировали компьютер. Раньше
    /// микрофон продолжал писать, а выключить его было нечем.
    ///
    /// Печатать дальше ничего не будем, но и сказанное не теряем: расшифровка
    /// уйдёт в <see cref="TextNotInserted"/>.
    /// </summary>
    public void EndVoice()
    {
        if (!_recorder.IsRecording && !_transcribing) return;
        _voiceDetached = true;
        StopVoice();
    }

    /// <param name="window">
    /// Окно, в котором нажали «стоп»: если вживую ещё ничего не напечатано, текст
    /// пойдёт туда. Ноль — остановились сами, тогда окно, где диктовка началась.
    /// </param>
    private void StopVoice(IntPtr window = default)
    {
        if (!_recorder.IsRecording) return;

        _voiceTick.Stop();
        var wav = _recorder.Stop();
        VoiceRecordingChanged?.Invoke(this, false);
        // Черновик, который ещё считается, уже не нужен — пусть не отнимает
        // процессор у итогового прохода.
        _voiceCts?.Cancel();
        var voice = _voice;
        if (wav == null || voice == null) { VoiceFinished?.Invoke(this, EventArgs.Empty); return; }
        var target = new Place(window == IntPtr.Zero ? _voicePlace.Window : window,
            Volatile.Read(ref _activity));

        VoiceRecognising?.Invoke(this, EventArgs.Empty);
        _transcribing = true;
        Task.Run(async () =>
        {
            try { return (Text: await voice.FinishAsync(wav), Error: (Exception?)null); }
            catch (Exception ex) { return (Text: (string?)null, Error: ex); }
        }).ContinueWith(t =>
        {
            var (text, error) = t.Result;
            _uiContext.Post(_ =>
            {
                _transcribing = false;
                if (error != null)
                {
                    VoiceFinished?.Invoke(this, EventArgs.Empty);
                    VoiceFailed?.Invoke(this, error);
                    return;
                }

                // Пустая расшифровка при уже напечатанном тексте — не повод
                // стирать напечатанное: молчание в конце фразы обычное дело.
                bool lost = false;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    // Отправили сообщение, не остановив диктовку: всё сказанное
                    // уже напечатано, и тревожить человека незачем.
                    lost = !ApplyVoiceText(text, target) && !SameWords(text, _voiceTyped);
                }
                _voiceTyped = string.Empty;
                VoiceFinished?.Invoke(this, EventArgs.Empty);
                if (lost) TextNotInserted?.Invoke(this, text!);
            }, null);
        });
    }

    /// <summary>
    /// Замена в выделенном тексте. Выделение читаем ДО показа диалога: окно
    /// заберёт фокус, и вторая попытка прочитать выделение уже ничего не даст.
    /// </summary>
    private void RunReplace(IntPtr window)
    {
        if (_readingSelection) return;
        Sender.WaitForModifiersReleased();
        Sender.ReleaseHotkeyModifiers();

        if (!StillActive(window)) return;
        var selection = ReadSelection(window);
        if (string.IsNullOrEmpty(selection))
        {
            ReplaceNeedsSelection?.Invoke(this, EventArgs.Empty);
            return;
        }

        // Запоминаем, куда возвращаться: диалог заберёт фокус себе, а печатать
        // результат надо в то окно, где лежит выделение, а не в последнее
        // активное — им к моменту закрытия может оказаться что угодно.
        _replaceTarget = window;

        // Пока окно замены открыто, хоткеи молчат, и остановить диктовку было
        // бы нечем. Сказанное не пропадёт: оно уйдёт в TextNotInserted.
        StopVoice();
        ReplaceRequested?.Invoke(this, selection);
    }

    /// <summary>
    /// Печатает результат замены поверх выделения. null — человек передумал
    /// или менять оказалось нечего.
    /// </summary>
    public void ApplyReplacement(string? text)
    {
        // Выделение всё ещё активно — ввод перетирает его сам, стирать нечего.
        TypeInto(_replaceTarget, text);
        _replaceTarget = IntPtr.Zero;
    }

    /// <summary>
    /// Список сниппетов. Окно, куда вставлять, запоминаем ДО показа: список
    /// заберёт фокус, а к его закрытию последним активным может оказаться
    /// что угодно.
    /// </summary>
    private void RunSnippetPicker(IntPtr window)
    {
        // Список уже открыт (хоткеи в нём работают): второй поверх первого
        // запомнил бы целью сам список.
        if (_readingSelection || _pickerOpen) return;
        Sender.WaitForModifiersReleased();
        Sender.ReleaseHotkeyModifiers();
        if (!StillActive(window)) return;
        _snippetTarget = window;
        _pickerOpen = true;
        try { SnippetPickerRequested?.Invoke(this, EventArgs.Empty); }
        finally { _pickerOpen = false; }
    }

    private bool _pickerOpen;

    /// <summary>Печатает выбранный сниппет у курсора. null — человек передумал.</summary>
    public void InsertSnippet(string? text)
    {
        TypeInto(_snippetTarget, text);
        _snippetTarget = IntPtr.Zero;
    }

    /// <summary>
    /// Вернуть фокус окну, из которого открыли наш диалог, и напечатать туда
    /// текст. Окна уже нет или фокус перехватили — не печатаем: иначе сниппет
    /// уходил в следующее окно, а в терминале каждая его строка выполнялась бы.
    /// </summary>
    private void TypeInto(IntPtr target, string? text)
    {
        if (string.IsNullOrEmpty(text)) return;

        NoteActivity();
        if (target != IntPtr.Zero)
        {
            SetForegroundWindow(target);
            // Возврат фокуса не мгновенный: без паузы первые символы уходят
            // ещё закрывающемуся диалогу и пропадают.
            Thread.Sleep(120);
        }

        Sender.WaitForModifiersReleased();
        if (target == IntPtr.Zero || !Sender.SendUnicode(text!, target))
            TextNotInserted?.Invoke(this, text!);
        ResetAll();
    }

    /// <summary>
    /// Переключает системную раскладку и помечает смену как нашу, чтобы
    /// LayoutTracker не принял её за ручное переключение пользователем
    /// и не сбросил ленту — иначе следующее нажатие хоткея не смогло бы
    /// расширить область.
    /// </summary>
    private void SwitchSystemLayout(KeyboardLayout? target)
    {
        if (target == null) return;

        _layoutTracker.NoteSelfSwitch();
        LayoutSwitcher.SwitchTo(target);
    }

    public void Dispose()
    {
        // Каждый шаг отдельно: при выходе сбой одного не должен оставить
        // остальное неосвобождённым — а исключение отсюда показывало окно
        // ошибки, и процесс жил дальше, держа файлы, которые меняет инсталлятор.
        Quietly(() => { _hookWatchdog.Stop(); _hookWatchdog.Dispose(); });
        Quietly(() => Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch);
        Quietly(() => { _voiceTick.Stop(); _voiceTick.Dispose(); });
        Quietly(() => { _voiceCts?.Cancel(); _voiceCts?.Dispose(); });
        Quietly(_recorder.Dispose);
        Quietly(VoiceInput.Unload);
        Quietly(Translator.Unload);
        Quietly(_kbHook.Dispose);
        Quietly(_mouseHook.Dispose);
        Quietly(_fgWatcher.Dispose);
        // Последним: хуки снимаются В НЁМ, до этого поток нужен живым.
        Quietly(_inputThread.Dispose);
    }

    private static void Quietly(Action step)
    {
        try { step(); }
        catch (Exception ex) { Log.Write($"при выходе: {ex.GetType().Name}: {ex.Message}"); }
    }
}
