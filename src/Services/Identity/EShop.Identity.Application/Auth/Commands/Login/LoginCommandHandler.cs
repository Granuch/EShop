using System.Diagnostics;
using MediatR;
using EShop.BuildingBlocks.Application;
using EShop.Identity.Domain.Entities;
using EShop.Identity.Domain.Interfaces;
using EShop.Identity.Domain.Security;
using EShop.Identity.Application.Telemetry;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace EShop.Identity.Application.Auth.Commands.Login;

/// <summary>
/// Handler for user login with comprehensive brute-force protection
/// </summary>
public class LoginCommandHandler : IRequestHandler<LoginCommand, Result<LoginResponse>>
{
    /// <summary>
    /// Correct password, unconfirmed address, while <c>SignIn.RequireConfirmedEmail</c> is on — strict mode, which is
    /// off by default since soft email verification (then an unconfirmed account signs in and only ordering needs the
    /// confirmation).
    /// <c>AuthController</c> answers it with 403 rather than 401 — the caller is authenticated and
    /// still refused — so a client can tell it apart and offer a new confirmation link.
    /// </summary>
    public static readonly Error EmailNotConfirmed = new(
        "Auth.EmailNotConfirmed",
        "Confirm your email address before signing in. You can request a new confirmation link.");

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly ITokenService _tokenService;
    private readonly ILoginAttemptTracker _loginAttemptTracker;
    private readonly IUserRepository _userRepository;
    private readonly IRolePermissionResolver _permissionResolver;
    private readonly ILogger<LoginCommandHandler> _logger;

    public LoginCommandHandler(
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        ITokenService tokenService,
        ILoginAttemptTracker loginAttemptTracker,
        IUserRepository userRepository,
        IRolePermissionResolver permissionResolver,
        ILogger<LoginCommandHandler> logger)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _tokenService = tokenService;
        _loginAttemptTracker = loginAttemptTracker;
        _userRepository = userRepository;
        _permissionResolver = permissionResolver;
        _logger = logger;
    }

    public async Task<Result<LoginResponse>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        using var activity = Telemetry.IdentityActivitySource.Source.StartActivity("Identity.Login");
        using var timer = IdentityTelemetry.MeasureLoginDuration();

        // Step 1: Validate login attempt using brute-force protection
        // This checks all protection layers before processing credentials
        var ipAddress = request.IpAddress ?? "unknown";
        var validation = await _loginAttemptTracker.ValidateAttemptAsync(
            request.Email,
            ipAddress,
            cancellationToken);

        if (!validation.IsAllowed)
        {
            // Record metrics for blocked attempts
            switch (validation.BlockReason)
            {
                case BlockReason.Throttled:
                    IdentityTelemetry.RecordThrottledAttempt(validation.ThrottleDelaySeconds!.Value);
                    _logger.LogWarning(
                        "Login attempt throttled. HashedEmail={HashedEmail}, IP={IpAddress}, DelaySeconds={DelaySeconds}",
                        IdentifierHasher.HashShort(request.Email), ipAddress, validation.ThrottleDelaySeconds);
                    break;

                case BlockReason.AccountLocked:
                    IdentityTelemetry.RecordAccountLocked("brute_force_protection");
                    _logger.LogWarning(
                        "Login attempt for locked account. HashedEmail={HashedEmail}, IP={IpAddress}",
                        IdentifierHasher.HashShort(request.Email), ipAddress);
                    break;

                case BlockReason.IpBlocked:
                    IdentityTelemetry.RecordIpBlocked("excessive_failures");
                    _logger.LogWarning(
                        "Login attempt from blocked IP. IP={IpAddress}",
                        ipAddress);
                    break;

                case BlockReason.DistributedAttackDetected:
                    IdentityTelemetry.RecordDistributedAttackDetected();
                    _logger.LogWarning(
                        "Distributed attack pattern detected. HashedEmail={HashedEmail}, IP={IpAddress}",
                        IdentifierHasher.HashShort(request.Email), ipAddress);
                    break;
            }

            IdentityTelemetry.RecordLoginFailure(validation.BlockReason?.ToString() ?? "blocked");
            activity?.SetStatus(ActivityStatusCode.Error, "too_many_attempts");

            // Return generic error message to prevent account enumeration
            return Result<LoginResponse>.Failure(
                new Error("Auth.TooManyAttempts", validation.Message ?? "Too many login attempts. Please try again later"));
        }

        // Step 2: Perform constant-time user lookup and password validation
        // This section is designed to take approximately the same time regardless of whether user exists
        var user = await _userManager.FindByEmailAsync(request.Email);

        bool isPasswordValid = false;
        bool isLockedOut = false;
        bool isNotAllowed = false;
        string? failureReason = null;

        if (user != null)
        {
            // User exists - perform read-only password check
            // Using CheckPasswordAsync instead of CheckPasswordSignInAsync to avoid
            // ConcurrencyStamp conflicts during concurrent logins (CheckPasswordSignInAsync
            // calls ResetAccessFailedCountAsync -> UpdateAsync which modifies ConcurrencyStamp)
            isPasswordValid = await _userManager.CheckPasswordAsync(user, request.Password);
            isLockedOut = await _userManager.IsLockedOutAsync(user);
            isNotAllowed = !await _signInManager.CanSignInAsync(user);
        }
        else
        {
            // User doesn't exist - perform dummy password hash verification
            // This prevents timing attacks that could reveal user existence
            var passwordHasher = new PasswordHasher<ApplicationUser>();
            var dummyUser = new ApplicationUser { Email = request.Email };

            const string dummyHash = "AQAAAAIAAYagAAAAEJKt5pCLQs+Y8VK0GBH5RLhHMDWNz0W9EJkWJu7gf9LVvHdFYjQYGKLVQFQVnRPW3Q==";
            passwordHasher.VerifyHashedPassword(dummyUser, dummyHash, request.Password);

            isPasswordValid = false;
            failureReason = "user_not_found";
        }

        // Step 3: Validate account state and credentials
        bool canProceed = true;

        if (user == null)
        {
            canProceed = false;
            failureReason = "user_not_found";
        }
        else if (!user.IsActive)
        {
            canProceed = false;
            failureReason = "account_disabled";
            _logger.LogWarning("Login attempt for inactive/deleted user. UserId={UserId}, IsActive={IsActive}, IsDeleted={IsDeleted}",
                user.Id, user.IsActive, user.IsDeleted);
        }
        else if (isLockedOut || await _userManager.IsLockedOutAsync(user))
        {
            canProceed = false;
            failureReason = "account_locked";
            _logger.LogWarning("Login attempt for locked account. UserId={UserId}, LockoutEnd={LockoutEnd}",
                user.Id, user.LockoutEnd);
        }
        else if (!isPasswordValid)
        {
            canProceed = false;
            failureReason = "invalid_password";
            _logger.LogWarning("Invalid password attempt. UserId={UserId}, IP={IpAddress}",
                user.Id, request.IpAddress);
        }
        else if (isNotAllowed && IsBlockedOnlyByAnUnconfirmedEmail(user))
        {
            // The one refusal that names its reason, and only AFTER the password has been checked:
            // a caller who does not know the password still gets the uniform 401 above, so this
            // reveals "unconfirmed" to nobody but the account's owner — who needs it, or the client
            // cannot offer "resend the confirmation email". It is not a failed attempt either: the
            // credentials were right, and counting it would throttle, then lock, a user for trying
            // to log in before clicking their link.
            _logger.LogInformation("Login refused until the email is confirmed. UserId={UserId}", user.Id);
            IdentityTelemetry.RecordLoginFailure("email_not_confirmed");
            activity?.SetStatus(ActivityStatusCode.Error, "email_not_confirmed");
            return Result<LoginResponse>.Failure(EmailNotConfirmed);
        }
        else if (isNotAllowed)
        {
            // CanSignInAsync also consults phone and account confirmation; neither is enabled here,
            // so this is unreachable today, and it stays behind the uniform answer if it ever is.
            canProceed = false;
            failureReason = "sign_in_not_allowed";
            _logger.LogWarning("Login attempt not allowed to sign in. UserId={UserId}", user.Id);
        }

        // Step 4: Handle failed login attempts
        if (!canProceed)
        {
            // Record failed attempt for brute-force tracking
            await _loginAttemptTracker.RecordFailedAttemptAsync(
                request.Email,
                ipAddress,
                cancellationToken);

            IdentityTelemetry.RecordLoginFailure(failureReason ?? "unknown");
            activity?.SetStatus(ActivityStatusCode.Error, failureReason ?? "unknown");

            // Return uniform error message to prevent account enumeration
            // Don't reveal whether user exists, account is locked, or password is wrong
            return Result<LoginResponse>.Failure(new Error("Auth.InvalidCredentials", "Invalid email or password"));
        }

        // Step 5: Handle 2FA if enabled
        if (user!.TwoFactorEnabled && string.IsNullOrEmpty(request.TwoFactorCode))
        {
            _logger.LogInformation("2FA required for login. UserId={UserId}", user.Id);
            IdentityTelemetry.RecordLogin2FARequired();
            return Result<LoginResponse>.Success(new LoginResponse
            {
                Requires2FA = true
            });
        }

        if (user.TwoFactorEnabled && !string.IsNullOrEmpty(request.TwoFactorCode))
        {
            var is2faValid = await _userManager.VerifyTwoFactorTokenAsync(
                user, 
                _userManager.Options.Tokens.AuthenticatorTokenProvider, 
                request.TwoFactorCode);

            if (!is2faValid)
            {
                // Record failed attempt for invalid 2FA
                await _loginAttemptTracker.RecordFailedAttemptAsync(
                    request.Email,
                    ipAddress,
                    cancellationToken);

                _logger.LogWarning("Invalid 2FA code. UserId={UserId}", user.Id);
                IdentityTelemetry.RecordLoginFailure("invalid_2fa");
                activity?.SetStatus(ActivityStatusCode.Error, "invalid_2fa");
                return Result<LoginResponse>.Failure(new Error("Auth.Invalid2FA", "Invalid two-factor code"));
            }
        }

        // Step 6: Generate tokens and complete successful login
        var accessToken = await _tokenService.GenerateAccessTokenAsync(user, cancellationToken);
        var refreshToken = await _tokenService.GenerateRefreshTokenAsync(user.Id, request.IpAddress ?? "unknown", cancellationToken);

        // Update last login info. This goes through the repository's ExecuteUpdate path rather
        // than UserManager.UpdateAsync, and the difference is load-bearing: UpdateAsync puts
        // ASP.NET Identity's ConcurrencyStamp in the WHERE clause, so simultaneous logins by one
        // user raced. The loser got a failed IdentityResult, which the old code here logged and
        // shrugged off as "non-critical" — but the entity stayed tracked as Modified with a stale
        // stamp, so TransactionBehavior's commit re-issued the same doomed UPDATE and the
        // DbUpdateConcurrencyException escaped this handler as a 500. Ten concurrent logins
        // produced one success and nine 500s. Last-login is telemetry, so last-writer-wins is
        // correct and losing the race must never fail authentication.
        await _userRepository.UpdateLastLoginAsync(
            user.Id, DateTime.UtcNow, request.IpAddress, cancellationToken);

        // Clear failed attempt tracking on successful login
        await _loginAttemptTracker.RecordSuccessfulLoginAsync(request.Email, cancellationToken);

        var roles = await _userManager.GetRolesAsync(user);
        var permissions = await _permissionResolver.GetPermissionsAsync(roles, cancellationToken);

        _logger.LogInformation("User logged in successfully. UserId={UserId}, IP={IpAddress}",
            user.Id, request.IpAddress);
        IdentityTelemetry.RecordLoginSuccess();
        activity?.SetTag("user.id", user.Id);

        return Result<LoginResponse>.Success(new LoginResponse
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresIn = _tokenService.AccessTokenExpirationSeconds,
            TokenType = "Bearer",
            Requires2FA = false,
            User = new UserDto
            {
                Id = user.Id,
                Email = user.Email!,
                FirstName = user.FirstName,
                LastName = user.LastName,
                EmailConfirmed = user.EmailConfirmed,
                Roles = roles.ToList(),
                Permissions = permissions.ToList()
            }
        });
    }

    /// <summary>
    /// Whether an unconfirmed address is what <c>CanSignInAsync</c> refused on. Read from the
    /// options rather than assumed, so a host with <c>RequireConfirmedEmail</c> off can never answer
    /// <see cref="EmailNotConfirmed"/>.
    /// </summary>
    private bool IsBlockedOnlyByAnUnconfirmedEmail(ApplicationUser user)
        => _userManager.Options.SignIn.RequireConfirmedEmail
           && !user.EmailConfirmed
           && !_userManager.Options.SignIn.RequireConfirmedPhoneNumber
           && !_userManager.Options.SignIn.RequireConfirmedAccount;
}
