using CryptoExchange.Net.Objects.Errors;
using CryptoManager.Net.ApiModels.Requests;
using CryptoManager.Net.Auth;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Email;
using CryptoManager.Net.Models.Response;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace CryptoManager.Net.Controllers
{
    [ApiController]
    [Route("[controller]")]
    public class UsersController : ApiController
    {
        private readonly ILogger _logger;
        private readonly IConfiguration _configuration;
        private readonly JwtService _jwtService;
        private readonly AuthService _authService;
        private readonly IEmailSender _emailSender;
        private readonly ITelegramNotifier _telegramNotifier;
        private readonly ITelegramBotApiClient _telegramApiClient;

        public UsersController(ILogger<UsersController> logger, IConfiguration configuration, JwtService jwtService, AuthService authService, IEmailSender emailSender, ITelegramNotifier telegramNotifier, ITelegramBotApiClient telegramApiClient, TrackerContext dbContext) : base(dbContext)
        {
            _logger = logger;
            _authService = authService;
            _jwtService = jwtService;
            _configuration = configuration;
            _emailSender = emailSender;
            _telegramNotifier = telegramNotifier;
            _telegramApiClient = telegramApiClient;
        }

        [HttpPost("login")]
        [AllowAnonymous]
        public async Task<ApiResult<ApiUser>> LoginAsync(LoginRequest request)
        {
            var user = await _dbContext.Users.Include(x => x.ApiKeys).SingleOrDefaultAsync(x => x.Email == request.Email);
            if (user == null)
            {
                _logger.LogDebug("Login failed for {Email}, no user found", request.Email);
                return ApiResult<ApiUser>.Error(ApiErrors.LoginFailed);
            }

            var hasher = new PasswordHasher<User>();
            var result = hasher.VerifyHashedPassword(user, user.Password, request.Password);
            if (result == PasswordVerificationResult.Failed)
            {
                _logger.LogDebug("Login failed for {Email}, password doesn't match", request.Email);
                return ApiResult<ApiUser>.Error(ApiErrors.LoginFailed);
            }

            if (!user.EmailConfirmed)
            {
                _logger.LogDebug("Login failed for {Email}, email not confirmed", request.Email);
                return ApiResult<ApiUser>.Error(ApiErrors.EmailNotConfirmed);
            }

            _logger.LogDebug("Successful login for {Email}", request.Email);
            var jwt = _jwtService.GenerateJwtToken(user);
            var refreshToken = await _authService.CreateRefreshTokenAsync(user.Id);

            Response.Cookies.Append("refreshToken", refreshToken.Token, new CookieOptions
            {
                Expires = refreshToken.ExpireTime,
                HttpOnly = true,
                SameSite = SameSiteMode.None,
                Secure = true
            });

            return ApiResult<ApiUser>.Ok(new ApiUser
            {
                Id = user.Id,
                Email = request.Email,
                AuthenticatedExchanges = user.ApiKeys.Select(x => x.Exchange).ToArray(),
                Jwt = jwt
            });
        }

        [HttpPost("refresh")]
        [AllowAnonymous]
        public async Task<ApiResult<ApiUser>> RefreshAsync()
        {
            var refreshToken = Request.Cookies["refreshToken"];
            if (string.IsNullOrEmpty(refreshToken))
            {
                _logger.LogDebug("Refresh token not in request");
                return ApiResult<ApiUser>.Error(ApiErrors.RefreshFailed);
            }

            var dbToken = await _dbContext.RefreshTokens.SingleOrDefaultAsync(x => x.Token == refreshToken);
            if (dbToken == null || dbToken.ExpireTime < DateTime.UtcNow)
            {
                _logger.LogDebug("Refresh token not found in database");
                return ApiResult<ApiUser>.Error(ApiErrors.RefreshFailed);
            }

            var user = await _dbContext.Users.Include(x => x.ApiKeys).SingleAsync(x => x.Id == dbToken.UserId);
            var jwt = _jwtService.GenerateJwtToken(user);
            var newRefreshToken = await _authService.RefreshRefreshTokenAsync(dbToken.Id);

            Response.Cookies.Append("refreshToken", newRefreshToken.Token, new CookieOptions
            {
                Expires = newRefreshToken.ExpireTime,
                HttpOnly = true,
                SameSite = SameSiteMode.None,
                Secure = true
            });

            _logger.LogDebug("Successful refreshed token for {Email}", user.Email);
            return ApiResult<ApiUser>.Ok(new ApiUser
            {
                Id = user.Id,
                Email = user.Email,
                AuthenticatedExchanges = user.ApiKeys.Select(x => x.Exchange).ToArray(),
                Jwt = jwt
            });
        }

        [HttpPost("logout")]
        public async Task<ApiResult> LogoutAsync()
        {
            var refreshToken = Request.Cookies["refreshToken"];
            if (string.IsNullOrEmpty(refreshToken))
            {
                _logger.LogDebug("Refresh token not in request");
                return ApiResult.Ok();
            }

            var dbToken = await _dbContext.RefreshTokens.SingleOrDefaultAsync(x => x.Token == refreshToken);
            if (dbToken == null || dbToken.ExpireTime < DateTime.UtcNow)
            {
                _logger.LogDebug("Refresh token not found in database");
                return ApiResult<ApiUser>.Error(ApiErrors.RefreshFailed);
            }

            _dbContext.RefreshTokens.Remove(dbToken);
            await _dbContext.SaveChangesAsync();

            _logger.LogDebug("Successful logout for {Id}", dbToken.UserId);
            return ApiResult.Ok();
        }

        [HttpGet]
        [ResponseCache(NoStore = true)]
        public async Task<ApiResult<ApiUser>> GetUserAsync()
        {
            var user = await _dbContext.Users.Include(x => x.ApiKeys).SingleAsync(x => x.Id == UserId);

            return ApiResult<ApiUser>.Ok(new ApiUser
            {
                Id = user.Id,
                Email = user.Email,
                AuthenticatedExchanges = user.ApiKeys.Select(x => x.Exchange).ToArray(),
                TelegramChatId = user.TelegramChatId,
                TelegramAlertsTopicId = user.TelegramAlertsTopicId,
                Username = user.Username,
                AvatarUrl = user.AvatarUrl,
                NotifyInfoEmail = user.NotifyInfoEmail,
                NotifyInfoTelegram = user.NotifyInfoTelegram,
                NotifyAlertEmail = user.NotifyAlertEmail,
                NotifyAlertTelegram = user.NotifyAlertTelegram,
                NotifyCloseEmail = user.NotifyCloseEmail,
                NotifyCloseTelegram = user.NotifyCloseTelegram
            });
        }

        [HttpPost("register")]
        [AllowAnonymous]
        public async Task<ApiResult<ApiUser>> RegisterAsync(RegisterRequest request, CancellationToken ct)
        {
            if (!_configuration.GetValue<bool>("RegistrationEnabled"))
                return ApiResult<ApiUser>.Error(ApiErrors.RegistrationDisabled);

            if (request.Email.Length < 6)
                return ApiResult<ApiUser>.Error(ErrorType.Unknown, null, "Email too short");

            if (request.Password.Length < 8)
                return ApiResult<ApiUser>.Error(ErrorType.Unknown, null, "Password too short");

            var user = await _dbContext.Users.SingleOrDefaultAsync(x => x.Email == request.Email, ct);
            if (user != null)
            {
                _logger.LogDebug("Register failed for {Email}, user already exists", request.Email);
                return ApiResult<ApiUser>.Error(ErrorType.Unknown, null, "User with email already exists");
            }

            // Toggle, not a removal: flip RequireEmailConfirmation back to true once email sending
            // (SendGrid) is actually working to re-enable the confirm-before-login flow - everything it
            // needs (UserTokens, confirm-email/resend-confirmation endpoints, the UI pages) stays in place
            // either way, this only changes what Register does at account-creation time.
            var requireEmailConfirmation = _configuration.GetValue<bool>("RequireEmailConfirmation");

            user = new User
            {
                Email = request.Email,
                CreateTime = DateTime.UtcNow,
                UpdateTime = DateTime.UtcNow,
                EmailConfirmed = !requireEmailConfirmation
            };
            var hasher = new PasswordHasher<User>();
            user.Password = hasher.HashPassword(user, request.Password);
            _dbContext.Users.Add(user);
            await _dbContext.SaveChangesAsync(ct);

            if (!requireEmailConfirmation)
            {
                _logger.LogInformation("Successful user registration for {Email} (email confirmation disabled)", request.Email);
                var directJwt = _jwtService.GenerateJwtToken(user);
                var directRefreshToken = await _authService.CreateRefreshTokenAsync(user.Id);
                Response.Cookies.Append("refreshToken", directRefreshToken.Token, new CookieOptions
                {
                    Expires = directRefreshToken.ExpireTime,
                    HttpOnly = true,
                    SameSite = SameSiteMode.None,
                    Secure = true
                });

                return ApiResult<ApiUser>.Ok(new ApiUser
                {
                    Id = user.Id,
                    Email = user.Email,
                    Jwt = directJwt
                });
            }

            _logger.LogInformation("Successful user registration for {Email}, awaiting email confirmation", request.Email);

            // Unlike forgot-password/resend-confirmation below, a failure here is surfaced to the caller
            // rather than swallowed behind a generic response - this app's registration is only ever
            // enabled for a small, known set of people (RegistrationEnabled), not a public signup form, so
            // there's little extra to leak by being honest, and a stranded "created but never confirmable"
            // account is worse than that.
            var sent = await TrySendConfirmationEmailAsync(user, ct);
            if (!sent)
                return ApiResult<ApiUser>.Error(ApiErrors.ConfirmationEmailFailed);

            return ApiResult<ApiUser>.Ok(new ApiUser
            {
                Id = user.Id,
                Email = user.Email
            });
        }

        [HttpPost("confirm-email")]
        [AllowAnonymous]
        public async Task<ApiResult<ApiUser>> ConfirmEmailAsync(ConfirmEmailRequest request, CancellationToken ct)
        {
            var token = await _dbContext.UserTokens.SingleOrDefaultAsync(x => x.Token == request.Token && x.Type == UserTokenType.EmailConfirmation, ct);
            if (token == null || token.UsedTime != null || token.ExpireTime < DateTime.UtcNow)
                return ApiResult<ApiUser>.Error(ApiErrors.InvalidOrExpiredToken);

            var user = await _dbContext.Users.Include(x => x.ApiKeys).SingleAsync(x => x.Id == token.UserId, ct);
            user.EmailConfirmed = true;
            token.UsedTime = DateTime.UtcNow;
            await _dbContext.SaveChangesAsync(ct);

            _logger.LogInformation("Email confirmed for {Email}", user.Email);

            // Log the user in immediately - same UX today's Register used to give before this feature
            // required a confirmation step in between.
            var jwt = _jwtService.GenerateJwtToken(user);
            var refreshToken = await _authService.CreateRefreshTokenAsync(user.Id);
            Response.Cookies.Append("refreshToken", refreshToken.Token, new CookieOptions
            {
                Expires = refreshToken.ExpireTime,
                HttpOnly = true,
                SameSite = SameSiteMode.None,
                Secure = true
            });

            return ApiResult<ApiUser>.Ok(new ApiUser
            {
                Id = user.Id,
                Email = user.Email,
                AuthenticatedExchanges = user.ApiKeys.Select(x => x.Exchange).ToArray(),
                Jwt = jwt
            });
        }

        [HttpPost("resend-confirmation")]
        [AllowAnonymous]
        public async Task<ApiResult> ResendConfirmationAsync(ResendConfirmationRequest request, CancellationToken ct)
        {
            // Generic response regardless of outcome - same anti-enumeration stance as forgot-password.
            var user = await _dbContext.Users.SingleOrDefaultAsync(x => x.Email == request.Email, ct);
            if (user != null && !user.EmailConfirmed)
                await TrySendConfirmationEmailAsync(user, ct);

            return ApiResult.Ok();
        }

        [HttpPost("forgot-password")]
        [AllowAnonymous]
        public async Task<ApiResult> ForgotPasswordAsync(ForgotPasswordRequest request, CancellationToken ct)
        {
            // Always the same generic response, regardless of whether the email exists or sending
            // succeeded - this endpoint is the classic account-enumeration vector, unlike Register.
            var user = await _dbContext.Users.SingleOrDefaultAsync(x => x.Email == request.Email, ct);
            if (user != null)
            {
                var resetLifeTime = _configuration.GetValue<int>("PasswordResetTokenLifeTimeMinutes");
                var token = CreateUserToken(user.Id, UserTokenType.PasswordReset, resetLifeTime);
                _dbContext.UserTokens.Add(token);
                await _dbContext.SaveChangesAsync(ct);

                var link = $"{GetFrontendBaseUrl()}/reset-password?token={Uri.EscapeDataString(token.Token)}";
                try
                {
                    await _emailSender.SendAsync(user.Email, "Reset your CoinMonster.Net password",
                        $"<p>Click the link below to reset your password. This link expires in {resetLifeTime} minutes.</p><p><a href=\"{link}\">{link}</a></p>", ct);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to send password reset email to {Email}", user.Email);
                    await _telegramNotifier.NotifyAsync($"⚠️ Failed to send password reset email to {user.Email} - check Email:SendGridApiKey/logs", ct);
                }

                // Redundant extra channel, not a replacement - email above always fires (guaranteed to
                // exist, confirmed at registration); Telegram only if the user linked their own chat id
                // (Config page). Sent to the USER's own chat id, not the admin's - a different overload
                // of ITelegramNotifier than the one Copytrading alerts use. No email address in the message
                // text itself (explicit ask) - the recipient's own chat id already identifies them, no need
                // to also print PII into a message that could be forwarded/screenshotted. NotifyLinkAsync,
                // not plain NotifyAsync - confirmed live that Telegram's own auto-link detection doesn't
                // reliably linkify an IP-literal/non-standard-port host (the Runtime deployment's own links),
                // rendering as inert plain text instead of something clickable.
                if (!string.IsNullOrEmpty(user.TelegramChatId))
                    await _telegramNotifier.NotifyLinkAsync("Password reset requested. Use this link to set a new password:", link, user.TelegramChatId, ct);
            }

            return ApiResult.Ok();
        }

        [HttpPost("reset-password")]
        [AllowAnonymous]
        public async Task<ApiResult<ApiUser>> ResetPasswordAsync(ResetPasswordRequest request, CancellationToken ct)
        {
            if (request.NewPassword.Length < 8)
                return ApiResult<ApiUser>.Error(ErrorType.Unknown, null, "Password too short");

            var token = await _dbContext.UserTokens.SingleOrDefaultAsync(x => x.Token == request.Token && x.Type == UserTokenType.PasswordReset, ct);
            if (token == null || token.UsedTime != null || token.ExpireTime < DateTime.UtcNow)
                return ApiResult<ApiUser>.Error(ApiErrors.InvalidOrExpiredToken);

            var user = await _dbContext.Users.Include(x => x.ApiKeys).SingleAsync(x => x.Id == token.UserId, ct);
            var hasher = new PasswordHasher<User>();
            user.Password = hasher.HashPassword(user, request.NewPassword);
            token.UsedTime = DateTime.UtcNow;

            // A reset means old sessions shouldn't silently continue - force re-login everywhere.
            var existingRefreshTokens = await _dbContext.RefreshTokens.Where(x => x.UserId == user.Id).ToListAsync(ct);
            _dbContext.RefreshTokens.RemoveRange(existingRefreshTokens);

            await _dbContext.SaveChangesAsync(ct);
            _logger.LogInformation("Password reset for {Email}, {Count} existing session(s) invalidated", user.Email, existingRefreshTokens.Count);

            var jwt = _jwtService.GenerateJwtToken(user);
            var refreshToken = await _authService.CreateRefreshTokenAsync(user.Id);
            Response.Cookies.Append("refreshToken", refreshToken.Token, new CookieOptions
            {
                Expires = refreshToken.ExpireTime,
                HttpOnly = true,
                SameSite = SameSiteMode.None,
                Secure = true
            });

            return ApiResult<ApiUser>.Ok(new ApiUser
            {
                Id = user.Id,
                Email = user.Email,
                AuthenticatedExchanges = user.ApiKeys.Select(x => x.Exchange).ToArray(),
                Jwt = jwt
            });
        }

        [HttpPut("telegram-chat-id")]
        public async Task<ApiResult> UpdateTelegramChatIdAsync(UpdateTelegramChatIdRequest request, CancellationToken ct)
        {
            var user = await _dbContext.Users.SingleAsync(x => x.Id == UserId, ct);
            user.TelegramChatId = string.IsNullOrWhiteSpace(request.ChatId) ? null : request.ChatId.Trim();
            await _dbContext.SaveChangesAsync(ct);
            return ApiResult.Ok();
        }

        /// <summary>Profile page's "Send test message" button - uses whatever chat id is currently saved on
        /// the user (not one passed from the client), so this only ever exercises the value that's actually
        /// persisted, not whatever's still unsaved in the form field.</summary>
        [HttpPost("telegram-test-message")]
        public async Task<ApiResult> SendTelegramTestMessageAsync(CancellationToken ct)
        {
            var user = await _dbContext.Users.SingleAsync(x => x.Id == UserId, ct);
            if (string.IsNullOrEmpty(user.TelegramChatId))
                return ApiResult.Error(ApiErrors.TelegramChatIdNotConfigured);

            var (sent, error) = await _telegramNotifier.SendTestMessageAsync(user.TelegramChatId, ct);
            return sent ? ApiResult.Ok() : ApiResult.Error(ApiErrors.TelegramTestMessageFailed(error));
        }

        [HttpPut("telegram-alerts-topic-id")]
        public async Task<ApiResult> UpdateTelegramAlertsTopicIdAsync(UpdateTelegramAlertsTopicRequest request, CancellationToken ct)
        {
            var user = await _dbContext.Users.SingleAsync(x => x.Id == UserId, ct);
            user.TelegramAlertsTopicId = string.IsNullOrWhiteSpace(request.TopicId) ? null : request.TopicId.Trim();
            await _dbContext.SaveChangesAsync(ct);
            return ApiResult.Ok();
        }

        /// <summary>Telegram-Themen feature's discovery wizard: same one-shot "replay whatever's still
        /// queued" getUpdates trick TG-1's discover-chats endpoint uses (offset: null), but filtered down to
        /// the user's already-saved TelegramChatId (unlike discover-chats, which discovers the chat itself,
        /// this discovers "topics" - message_thread_id - within a chat that's already known) and grouped by
        /// thread id. The user is expected to send a test message into the desired Telegram topic first, same
        /// UX as the chat-setup wizard.</summary>
        [HttpPost("telegram-discover-topics")]
        public async Task<ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>>> DiscoverTelegramTopicsAsync(CancellationToken ct)
        {
            var user = await _dbContext.Users.SingleAsync(x => x.Id == UserId, ct);
            if (string.IsNullOrEmpty(user.TelegramChatId))
                return ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>>.Error(ApiErrors.TelegramChatIdNotConfigured);

            var token = TelegramSystemBotTokenResolver.Resolve(_configuration);
            if (string.IsNullOrEmpty(token))
                return ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>>.Error(ApiErrors.TelegramBotTokenNotConfigured);

            var updates = await _telegramApiClient.GetUpdatesAsync(token, offset: null, timeoutSeconds: 3, ct);
            if (!updates.Success)
                return ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>>.Error(ApiErrors.TelegramTestMessageFailed(updates.Error));

            var topics = updates.Data!
                .Where(x => x.Chat.Id.ToString() == user.TelegramChatId && x.MessageThreadId != null)
                .GroupBy(x => x.MessageThreadId!.Value)
                .Select(g =>
                {
                    var latest = g.OrderByDescending(x => x.Date).First();
                    return new ApiTelegramDiscoveredTopic
                    {
                        ThreadId = g.Key,
                        LastMessageText = latest.Text ?? latest.Caption,
                        LastSeenAt = DateTimeOffset.FromUnixTimeSeconds(latest.Date).UtcDateTime
                    };
                });

            return ApiResult<IEnumerable<ApiTelegramDiscoveredTopic>>.Ok(topics);
        }

        [HttpPut("profile")]
        public async Task<ApiResult> UpdateProfileAsync(UpdateProfileRequest request, CancellationToken ct)
        {
            var user = await _dbContext.Users.SingleAsync(x => x.Id == UserId, ct);
            user.Username = string.IsNullOrWhiteSpace(request.Username) ? null : request.Username.Trim();
            user.AvatarUrl = string.IsNullOrWhiteSpace(request.AvatarUrl) ? null : request.AvatarUrl.Trim();
            await _dbContext.SaveChangesAsync(ct);
            return ApiResult.Ok();
        }

        [HttpPut("notification-preferences")]
        public async Task<ApiResult> UpdateNotificationPreferencesAsync(UpdateNotificationPreferencesRequest request, CancellationToken ct)
        {
            var user = await _dbContext.Users.SingleAsync(x => x.Id == UserId, ct);
            user.NotifyInfoEmail = request.NotifyInfoEmail;
            user.NotifyInfoTelegram = request.NotifyInfoTelegram;
            user.NotifyAlertEmail = request.NotifyAlertEmail;
            user.NotifyAlertTelegram = request.NotifyAlertTelegram;
            user.NotifyCloseEmail = request.NotifyCloseEmail;
            user.NotifyCloseTelegram = request.NotifyCloseTelegram;
            await _dbContext.SaveChangesAsync(ct);
            return ApiResult.Ok();
        }

        private async Task<bool> TrySendConfirmationEmailAsync(User user, CancellationToken ct)
        {
            var lifeTime = _configuration.GetValue<int>("EmailConfirmationTokenLifeTimeMinutes");
            var token = CreateUserToken(user.Id, UserTokenType.EmailConfirmation, lifeTime);
            _dbContext.UserTokens.Add(token);
            await _dbContext.SaveChangesAsync(ct);

            var link = $"{GetFrontendBaseUrl()}/confirm-email?token={Uri.EscapeDataString(token.Token)}";
            try
            {
                await _emailSender.SendAsync(user.Email, "Confirm your CoinMonster.Net account",
                    $"<p>Click the link below to confirm your account:</p><p><a href=\"{link}\">{link}</a></p>", ct);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to send confirmation email to {Email}", user.Email);
                return false;
            }
        }

        private static UserToken CreateUserToken(int userId, UserTokenType type, int lifeTimeMinutes)
        {
            return new UserToken
            {
                UserId = userId,
                Token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
                Type = type,
                ExpireTime = DateTime.UtcNow.AddMinutes(lifeTimeMinutes)
            };
        }

        // Reuses CorsOrigins (its first entry) as the UI's base URL rather than a dedicated config key -
        // it's already set correctly per environment (Bicep always puts the deployed UI's own URL first
        // for dev/prod; Development appsettings is already single-value and correct).
        //
        // Runtime (appsettings.Runtime.json) is the one exception: CorsOrigins there is the literal sentinel
        // "SAME_HOST_ANY" (see Program.cs's CORS policy) - not a URL at all, since the Runtime UI is reachable
        // via localhost, a LAN hostname, or a LAN IP, and there's no single fixed origin to bake into an
        // email/Telegram link. Confirmed live: using that sentinel literally produced an unclickable
        // "SAME_HOST_ANY/reset-password?token=..." link in the reset email/Telegram message. In that case,
        // derive the real origin from the incoming request instead - the browser's Origin header (always
        // present for this cross-port POST, confirmed by the CORS policy needing to validate it) reflects
        // exactly which of those three hosts the user is actually on, and Request.Host is a safe fallback if
        // it's ever missing (e.g. a non-browser client) since the CORS policy already only allows port 7301.
        private string GetFrontendBaseUrl()
        {
            var origins = _configuration["CorsOrigins"]?.Split(';', StringSplitOptions.RemoveEmptyEntries);
            if (origins != null && origins.Length > 0 && origins[0] != "SAME_HOST_ANY")
                return origins[0];

            var origin = Request.Headers.Origin.FirstOrDefault();
            return !string.IsNullOrEmpty(origin) ? origin : $"{Request.Scheme}://{Request.Host.Host}:7301";
        }
    }
}
