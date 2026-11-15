using Microsoft.EntityFrameworkCore;
using FluentValidation;
using AutoMapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using CinemaBooking.API.Data;
using CinemaBooking.API.Repositories.Interfaces;
using CinemaBooking.API.Repositories.Implementations;
using CinemaBooking.API.Services.Interfaces;
using CinemaBooking.API.Services.Implementations;
using CinemaBooking.API.SignalR;
using CinemaBooking.API.Helpers;
using CinemaBooking.API.BackgroundServices;
using CinemaBooking.API.Middleware;
using Microsoft.AspNetCore.RateLimiting;

namespace CinemaBooking.API
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            // Add DbContext
            builder.Services.AddDbContext<CinemaDbContext>(options =>
                options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

            // Add CORS
            builder.Services.AddCors(options =>
            {
                options.AddPolicy("AllowReactApp", policy =>
                {
                    policy.SetIsOriginAllowed(origin =>
                    {
                        if (Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                        {
                            return uri.Host == "localhost" || uri.Host == "127.0.0.1";
                        }
                        return false;
                    })
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
                });
            });

            // Add Repositories
            builder.Services.AddScoped<IUserRepository, UserRepository>();
            builder.Services.AddScoped<IMovieRepository, MovieRepository>();
            builder.Services.AddScoped<IBookingRepository, BookingRepository>();
            builder.Services.AddScoped<IPaymentRepository, PaymentRepository>();
            builder.Services.AddScoped<IShowtimeRepository, ShowtimeRepository>();
            builder.Services.AddScoped<ICinemaRepository, CinemaRepository>();
            builder.Services.AddScoped<INotificationRepository, NotificationRepository>();
            builder.Services.AddScoped<IPromotionRepository, PromotionRepository>();
            builder.Services.AddScoped<IReviewRepository, ReviewRepository>();
            builder.Services.AddScoped<IComboRepository, ComboRepository>();

            // Add Services
            builder.Services.AddScoped<IAuthService, AuthService>();
            builder.Services.AddScoped<IMovieService, MovieService>();
            builder.Services.AddScoped<IBookingService, BookingService>();
            builder.Services.AddScoped<IPaymentService, PaymentService>();
            builder.Services.AddScoped<INotificationService, CinemaBooking.API.Services.Implementations.NotificationService>();
            builder.Services.AddScoped<IShowtimeService, ShowtimeService>();
            builder.Services.AddScoped<CinemaBooking.API.Services.Implementations.BatchShowtimes.ShowtimeBatchValidator>();
            builder.Services.AddScoped<CinemaBooking.API.Services.Implementations.BatchShowtimes.ConflictDetectionService>();
            builder.Services.AddScoped<CinemaBooking.API.Services.Implementations.BatchShowtimes.BatchShowtimeEngine>();
            builder.Services.AddScoped<IBatchShowtimeService, CinemaBooking.API.Services.Implementations.BatchShowtimes.BatchShowtimeService>();
            builder.Services.AddScoped<CinemaBooking.API.Application.Common.Interfaces.IDistributedLock, CinemaBooking.API.Infrastructure.Locking.SqlDistributedLock>();
            builder.Services.AddScoped<CinemaBooking.API.Application.Common.Interfaces.IEventBus, CinemaBooking.API.Infrastructure.EventBus.SignalREventBus>();
            builder.Services.AddScoped<ISeatLockService, SeatLockService>();
            builder.Services.AddScoped<IAdminDashboardService, AdminDashboardService>();
            builder.Services.AddScoped<ICinemaService, CinemaService>();
            builder.Services.AddScoped<IPromotionService, PromotionService>();
            builder.Services.AddScoped<IPricingService, PricingService>();
            builder.Services.AddScoped<IReviewService, ReviewService>();
            builder.Services.AddScoped<IComboService, ComboService>();
            builder.Services.AddScoped<IGroupBookingService, GroupBookingService>();
            builder.Services.AddScoped<JwtHelper>();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();
            builder.Services.AddScoped<ISlugService, SlugService>();
            builder.Services.AddScoped<ILoyaltyService, LoyaltyService>();
            builder.Services.AddScoped<IStaffService, StaffService>();

            // Add SeatHoldPolicy Options and Service
            builder.Services.AddOptions<CinemaBooking.API.Models.SeatHoldPolicy.SeatHoldPolicyOptions>()
                .Bind(builder.Configuration.GetSection(CinemaBooking.API.Models.SeatHoldPolicy.SeatHoldPolicyOptions.SectionName))
                .ValidateDataAnnotations();
            builder.Services.AddScoped<ISeatHoldPolicyService, SeatHoldPolicyService>();

 
            // Add Distributed Caching
            builder.Services.AddDistributedMemoryCache();
            builder.Services.AddMemoryCache();
 
            // Add Background Services
            builder.Services.AddHostedService<BookingExpirationService>();
            builder.Services.AddHostedService<CinemaBooking.API.Infrastructure.Outbox.OutboxProcessor>();
            builder.Services.AddHostedService<LoyaltyPointsReleaseWorker>();

            // Add JWT Authentication
            var jwtSettings = builder.Configuration.GetSection("JwtSettings");
            var key = Encoding.ASCII.GetBytes(jwtSettings["Key"]!);

            builder.Services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.RequireHttpsMetadata = false;
                options.SaveToken = true;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(key),
                    ValidateIssuer = true,
                    ValidIssuer = jwtSettings["Issuer"],
                    ValidateAudience = true,
                    ValidAudience = jwtSettings["Audience"],
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero
                };
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        var accessToken = context.Request.Query["access_token"];
                        var path = context.HttpContext.Request.Path;
                        if (!string.IsNullOrEmpty(accessToken) &&
                            (path.StartsWithSegments("/hub/notifications") || path.StartsWithSegments("/hub/seat")))
                        {
                            context.Token = accessToken;
                        }
                        return Task.CompletedTask;
                    }
                };
            });

            // Add AutoMapper
            builder.Services.AddAutoMapper(typeof(Program));

            // Add SignalR
            builder.Services.AddSignalR();

            // Add Validators
            builder.Services.AddValidatorsFromAssemblyContaining<Program>();

            // Add Controllers
            builder.Services.AddControllers();

            // Add Response Compression
            builder.Services.AddResponseCompression(options =>
            {
                options.EnableForHttps = true;
            });

            // Add Rate Limiter
            builder.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.AddFixedWindowLimiter("fixed", opt =>
                {
                    opt.PermitLimit = 100;
                    opt.Window = TimeSpan.FromMinutes(1);
                    opt.QueueLimit = 10;
                    opt.QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst;
                });
                options.AddPolicy("BookingCreatePolicy", httpContext =>
                {
                    var userId = httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                                 ?? httpContext.User.FindFirst("id")?.Value
                                 ?? httpContext.User.FindFirst("UserId")?.Value;
                    var partitionKey = !string.IsNullOrEmpty(userId)
                        ? $"user_{userId}"
                        : $"ip_{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

                    return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
                        partitionKey,
                        _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 15,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0
                        });
                });
            });

            // Learn more about configuring Swagger/OpenAPI at https://aka.ms/aspnetcore/swashbuckle
            builder.Services.AddEndpointsApiExplorer();
            builder.Services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo { Title = "CinemaBooking.API", Version = "v1" });
                c.AddSecurityDefinition("Bearer", new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                {
                    Description = "JWT Authorization header using the Bearer scheme. Enter 'Bearer' [space] and then your token in the text input below. Example: 'Bearer 12345abcdef'",
                    Name = "Authorization",
                    In = Microsoft.OpenApi.Models.ParameterLocation.Header,
                    Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
                    Scheme = "Bearer"
                });

                c.AddSecurityRequirement(new Microsoft.OpenApi.Models.OpenApiSecurityRequirement
                {
                    {
                        new Microsoft.OpenApi.Models.OpenApiSecurityScheme
                        {
                            Reference = new Microsoft.OpenApi.Models.OpenApiReference
                            {
                                Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                                Id = "Bearer"
                              }
                         },
                         new string[] {}
                     }
                });
            });

            var app = builder.Build();

            // Seed Database
            using (var scope = app.Services.CreateScope())
            {
                var services = scope.ServiceProvider;
                try
                {
                    var context = services.GetRequiredService<CinemaDbContext>();
                    CinemaBooking.API.Data.Seeders.CinemaDbInitializer.Initialize(context);
                }
                catch (Exception ex)
                {
                    var logger = services.GetRequiredService<ILogger<Program>>();
                    logger.LogError(ex, "An error occurred while seeding the database.");
                }
            }

            // Enable Custom Middlewares in correct architectural order
            app.UseMiddleware<ExceptionMiddleware>();
            app.UseMiddleware<RequestLoggingMiddleware>();
            app.UseMiddleware<SecurityHeadersMiddleware>();
            app.UseResponseCompression();
            app.UseRateLimiter();

            // Configure the HTTP request pipeline.
            if (app.Environment.IsDevelopment())
            {
                app.UseSwagger();
                app.UseSwaggerUI();
            }

            app.UseHttpsRedirection();

            app.UseStaticFiles();

            app.UseRouting();

            app.UseCors("AllowReactApp");

            app.UseWebSockets();

            app.UseAuthentication();
            app.UseMiddleware<JwtMiddleware>();
            app.UseAuthorization();

            app.MapControllers();
            app.MapHub<SeatHub>("/hub/seat");
            app.MapHub<NotificationHub>("/hub/notifications");

            app.Run();
        }
    }
}
