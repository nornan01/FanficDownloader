using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using Telegram.Bot.Exceptions;
using FanficDownloader.Application.Services;
using FanficDownloader.Core.Models;
using FanficDownloader.Core.Formatting;
using FanficDownloader.Core.Utils;
using System.Collections.Concurrent;
using FanficDownloader.Bot.Services;
using FanficDownloader.Web.Services;
using Npgsql;

public class TelegramBotBackgroundService : BackgroundService
{
    private readonly IConfiguration _config;
    private readonly DownloadQueueService _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TelegramBotBackgroundService> _logger;
    private TelegramBotClient? _bot;

    private readonly ConcurrentDictionary<long, string> _pendingUrls = new();
    private readonly ConcurrentDictionary<long, Language> _userLanguages = new();

    // Telegram limits callback data to 64 bytes, too short for a URL, so the refresh
    // button carries a short key and the URL and format are kept here.
    private const string RefreshCallbackPrefix = "refresh:";
    private readonly ConcurrentDictionary<string, RefreshRequest> _refreshRequests = new();

    private sealed record RefreshRequest(string Url, string Format);

    public TelegramBotBackgroundService(
        IConfiguration config,
        DownloadQueueService queue,
        IServiceScopeFactory scopeFactory,
        ILogger<TelegramBotBackgroundService> logger)
    {
        _config = config;
        _queue = queue;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var token = _config["TG_BOT_TOKEN"];

        if (string.IsNullOrEmpty(token))
            throw new Exception("TG_BOT_TOKEN is not configured");

        _bot = new TelegramBotClient(token);

        var receiverOptions = new ReceiverOptions
        {
            AllowedUpdates = Array.Empty<UpdateType>()
        };

        _bot.StartReceiving(
            HandleUpdateAsync,
            HandleErrorAsync,
            receiverOptions,
            cancellationToken: stoppingToken
        );
        
        _logger.LogInformation("Telegram bot started");

        await Task.Delay(Timeout.Infinite, stoppingToken);
    }

    private async Task HandleUpdateAsync(
        ITelegramBotClient botClient,
        Update update,
        CancellationToken cancellationToken)
    {
        

        // ================= CALLBACK =================
        if (update.CallbackQuery is { } callback)
        {
            await botClient.AnswerCallbackQuery(callback.Id);

            var chatId = callback.Message!.Chat.Id;

            await botClient.EditMessageReplyMarkup(
                chatId: chatId,
                messageId: callback.Message!.MessageId,
                replyMarkup: null,
                cancellationToken: cancellationToken
            );

            var data = callback.Data;

            // === LANGUAGE SWITCH ===
            if (data!.StartsWith("lang:"))
            {
                var lang = data == "lang:ru"
                    ? Language.Russian
                    : Language.English;

                _userLanguages[chatId] = lang;

                var text = lang == Language.Russian
                    ? "🇷🇺 Язык установлен! Отправь ссылку на фанфик."
                    : "🇬🇧 Language set! Send me a fanfic link.";

                await botClient.SendMessage(
                    chatId,
                    text,
                    cancellationToken: cancellationToken
                );

                return;
            }

            // === REFRESH BUTTON ===
            if (data.StartsWith(RefreshCallbackPrefix))
            {
                if (!_refreshRequests.TryRemove(data[RefreshCallbackPrefix.Length..], out var refresh))
                {
                    // Requests live in memory only, so they are gone after a bot restart.
                    await botClient.SendMessage(
                        chatId,
                        T(chatId,
                            "This button has expired. Please send the link again.",
                            "Эта кнопка устарела. Отправь ссылку ещё раз."),
                        cancellationToken: cancellationToken
                    );
                    return;
                }

                await EnqueueDownloadAsync(botClient, chatId, refresh.Url, refresh.Format, bypassCache: true, cancellationToken);
                return;
            }

            // === FORMAT BUTTONS ===
            if (!_pendingUrls.TryGetValue(chatId, out var pendingUrl))
            {
                await botClient.SendMessage(
                    chatId,
                    "Фанфик не найден 😢",
                    cancellationToken: cancellationToken
                );
                return;
            }

            var format = data switch
            {
                "format:txt" => FanficFormats.Txt,
                "format:epub" => FanficFormats.Epub,
                _ => null
            };

            if (format is null)
            {
                _logger.LogWarning("Unknown callback data {Data} from chat {ChatId}", data, chatId);
                return;
            }

            await EnqueueDownloadAsync(botClient, chatId, pendingUrl, format, bypassCache: false, cancellationToken);

            _pendingUrls.TryRemove(chatId, out _);
            return;
        }

        // ================= MESSAGE =================
        if (update.Message is not { } message)
            return;

        if (message.Text is null)
            return;

        var connectionString = _config.GetConnectionString("Postgres");

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO bot_users (user_id, first_seen, last_seen)
            VALUES (@userId, NOW(), NOW())
            ON CONFLICT (user_id)
            DO UPDATE SET last_seen = NOW();
        ", connection);

        cmd.Parameters.AddWithValue("userId", message.From!.Id);

        await cmd.ExecuteNonQueryAsync();

        var chatIdMessage = message.Chat.Id;

        // === AUTO LANGUAGE DETECT ===
        if (!_userLanguages.ContainsKey(chatIdMessage))
        {
            var tgLang = message.From?.LanguageCode;

            if (tgLang == "ru" || tgLang == "uk" || tgLang == "be")
                _userLanguages[chatIdMessage] = Language.Russian;
            else
                _userLanguages[chatIdMessage] = Language.English;
        }

        // === /start ===
        if (message.Text == "/start")
        {
            var keyboard = new InlineKeyboardMarkup(new[]
            {
                new[]
                {
                    InlineKeyboardButton.WithCallbackData("🇬🇧 English", "lang:en"),
                    InlineKeyboardButton.WithCallbackData("🇷🇺 Русский", "lang:ru")
                }
            });

            var lang = GetUserLanguage(chatIdMessage);

            var text = lang == Language.Russian
                ? "👋 Привет!\n\nЯ бот для скачивания фанфиков 📚\nВыбери язык:"
                : "👋 Hello!\n\nI'm a bot for downloading fanfics 📚\nChoose your language:";

            await botClient.SendMessage(
                chatIdMessage,
                text,
                replyMarkup: keyboard,
                cancellationToken: cancellationToken
            );

            return;
        }

        // === URL ===
        var url = message.Text
            .Split(' ', '\n')
            .FirstOrDefault(x => x.StartsWith("http"));

        if (url is null)
        {
            await botClient.SendMessage(
                chatIdMessage,
                T(chatIdMessage, "I didn't find a link 😢", "Я не нашёл ссылку 😢"),
                cancellationToken: cancellationToken
            );
            return;
        }

        // Only a local check here: the fanfic page is fetched once, by the download itself,
        // and its description is sent as soon as the download has it.
        bool isSupported;
        using (var scope = _scopeFactory.CreateScope())
        {
            var downloadService = scope.ServiceProvider.GetRequiredService<FanficDownloadService>();
            isSupported = downloadService.IsSupportedUrl(url);
        }

        if (!isSupported)
        {
            await botClient.SendMessage(
                chatIdMessage,
                T(chatIdMessage,
                    "This website is not supported yet.",
                    "Этот сайт пока не поддерживается."),
                cancellationToken: cancellationToken
            );
            return;
        }

        _pendingUrls[chatIdMessage] = url;

        var keyboardFormat = new InlineKeyboardMarkup(new[]
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData("📄 TXT", "format:txt"),
                InlineKeyboardButton.WithCallbackData("📚 EPUB", "format:epub")
            }
        });

        await botClient.SendMessage(
            chatIdMessage,
            T(chatIdMessage,
                "Choose a format and I'll start downloading 👇",
                "Выбери формат, и я начну скачивание 👇"),
            replyMarkup: keyboardFormat,
            cancellationToken: cancellationToken
        );
    }

    private async Task EnqueueDownloadAsync(
        ITelegramBotClient botClient,
        long chatId,
        string url,
        string format,
        bool bypassCache,
        CancellationToken cancellationToken)
    {
        var progress = new DownloadProgress
        {
            OnInfoReady = fanfic => SendFanficInfoAsync(botClient, chatId, fanfic, cancellationToken)
        };
        var statusMessage = await botClient.SendMessage(
            chatId,
            T(chatId,
                "⏳ Preparing the file, it might take a few minutes...",
                "⏳ Готовлю файл, это может занять пару минут..."),
            cancellationToken: cancellationToken
        );

        var position = await _queue.EnqueueWithPosition(async (ct) =>
        {
            using var scope = _scopeFactory.CreateScope();
            var fanficService = scope.ServiceProvider.GetRequiredService<FanficService>();
            using var progressCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var progressTask = ReportProgressAsync(
                botClient,
                chatId,
                statusMessage.MessageId,
                progress,
                progressCts.Token);

            DateTime? cachedAt;

            try
            {
                cachedAt = format == FanficFormats.Epub
                    ? await fanficService.SendFanficAsEpubAsync(botClient, chatId, url, progress, bypassCache, ct)
                    : await fanficService.SendFanficAsTxtAsync(botClient, chatId, url, progress, bypassCache, ct);

                await UpdateProgressMessageAsync(
                    botClient,
                    chatId,
                    statusMessage.MessageId,
                    T(chatId,
                        "⏳ Preparing the file... 100% downloaded. Sending file...",
                        "⏳ Готовлю файл... 100% загружено. Отправляю файл..."),
                    ct);
            }
            catch (Exception)
            {
                await UpdateProgressMessageAsync(
                    botClient,
                    chatId,
                    statusMessage.MessageId,
                    T(chatId,
                        "❌ Download failed. Please try again later.",
                        "❌ Не удалось скачать файл. Попробуй позже."),
                    ct);
                throw;
            }
            finally
            {
                await progressCts.CancelAsync();

                try
                {
                    await progressTask;
                }
                catch (OperationCanceledException)
                {
                }
            }

            // Outside the try: the file is already delivered, so a failure here
            // must not be reported to the user as a failed download.
            if (cachedAt is { } savedAt)
                await OfferRefreshAsync(botClient, chatId, url, format, savedAt, ct);
        });

        await UpdateProgressMessageAsync(
            botClient,
            chatId,
            statusMessage.MessageId,
            T(chatId,
                $"⏳ You're #{position} in queue. Preparing the file...",
                $"⏳ Ты #{position} в очереди. Готовлю файл..."),
            cancellationToken);
    }

    // The description is a courtesy: failing to send it must not fail the download.
    private async Task SendFanficInfoAsync(
        ITelegramBotClient botClient,
        long chatId,
        Fanfic fanfic,
        CancellationToken ct)
    {
        try
        {
            var infoText = new FanficTelegramFormatter().FormatInfoMessage(fanfic);
            await botClient.SendMessage(chatId, infoText, cancellationToken: ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send fanfic info to chat {ChatId}, Url={Url}", chatId, fanfic.SourceUrl);
        }
    }

    // A cached file may miss chapters published after it was saved; let the user rebuild it.
    private async Task OfferRefreshAsync(
        ITelegramBotClient botClient,
        long chatId,
        string url,
        string format,
        DateTime cachedAt,
        CancellationToken ct)
    {
        var key = Guid.NewGuid().ToString("N");
        _refreshRequests[key] = new RefreshRequest(url, format);

        var keyboard = new InlineKeyboardMarkup(new[]
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData(
                    T(chatId, "🔄 Refresh", "🔄 Обновить"),
                    RefreshCallbackPrefix + key)
            }
        });

        var date = cachedAt.ToString("dd.MM.yyyy");

        await botClient.SendMessage(
            chatId,
            T(chatId,
                $"📦 This file was saved on {date}.\nIf new chapters came out since then, press \"Refresh\" and I'll download the latest version.",
                $"📦 Этот файл был сохранён {date}.\nЕсли с тех пор в фанфике вышли новые главы, нажми «Обновить», и я скачаю свежую версию."),
            replyMarkup: keyboard,
            cancellationToken: ct
        );
    }

    private Language GetUserLanguage(long chatId)
    {
        if (_userLanguages.TryGetValue(chatId, out var lang))
            return lang;

        return Language.English;
    }

    private string T(long chatId, string en, string ru)
    {
        return GetUserLanguage(chatId) == Language.Russian ? ru : en;
    }

    private Task HandleErrorAsync(
        ITelegramBotClient botClient,
        Exception exception,
        CancellationToken cancellationToken)
    {
        Console.WriteLine(exception);
        return Task.CompletedTask;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping Telegram bot");
        await base.StopAsync(cancellationToken);
        _logger.LogInformation("Telegram bot stopped");
    }

    private async Task ReportProgressAsync(
        ITelegramBotClient botClient,
        long chatId,
        int messageId,
        DownloadProgress progress,
        CancellationToken cancellationToken)
    {
        string? lastText = null;

        while (!cancellationToken.IsCancellationRequested)
        {
            var text = BuildProgressText(chatId, progress);

            if (!string.Equals(text, lastText, StringComparison.Ordinal))
            {
                await UpdateProgressMessageAsync(
                    botClient,
                    chatId,
                    messageId,
                    text,
                    cancellationToken);

                lastText = text;
            }

            await Task.Delay(1000, cancellationToken);
        }
    }

    private string BuildProgressText(long chatId, DownloadProgress progress)
    {
        var total = progress.TotalChapters;
        var completed = progress.CompletedChapters;

        if (total <= 0)
        {
            return T(chatId,
                "⏳ Preparing the file, it might take a few minutes...",
                "⏳ Готовлю файл, это может занять пару минут...");
        }

        var percent = (int)Math.Clamp(Math.Floor((double)completed / total * 100), 0, 100);

        return T(chatId,
            $"⏳ Preparing the file... {percent}% downloaded ({completed}/{total} chapters)",
            $"⏳ Готовлю файл... {percent}% загружено ({completed}/{total} глав)");
    }

    private async Task UpdateProgressMessageAsync(
        ITelegramBotClient botClient,
        long chatId,
        int messageId,
        string text,
        CancellationToken cancellationToken)
    {
        try
        {
            await botClient.EditMessageText(
                chatId,
                messageId,
                text,
                cancellationToken: cancellationToken);
        }
        catch (ApiRequestException ex) when (ex.Message.Contains("message is not modified", StringComparison.OrdinalIgnoreCase))
        {
        }
    }
}
