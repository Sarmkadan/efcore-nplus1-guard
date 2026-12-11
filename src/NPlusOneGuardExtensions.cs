// Copyright (c) 2023-present EF Core N+1 Guard contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

#nullable enable

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Extension methods for configuring N+1 query detection in EF Core.
/// </summary>
public static class NPlusOneGuardExtensions
{
    /// <summary>
    /// Configures and enables N+1 query detection for the DbContext.
    /// </summary>
    /// <param name="builder">The DbContextOptionsBuilder to configure.</param>
    /// <param name="configure">Optional action to configure NPlusOneGuardOptions.</param>
    /// <param name="onDetected">Optional callback invoked when N+1 query is detected.</param>
    /// <returns>The configured DbContextOptionsBuilder.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="builder"/> is <see langword="null"/>.</exception>
    public static DbContextOptionsBuilder UseNPlusOneGuard(
        this DbContextOptionsBuilder builder,
        Action<NPlusOneGuardOptions>? configure = null,
        Action<NPlusOneIncident>? onDetected = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return AddInterceptor(builder, configure, onDetected, loggerFactory: null, Array.Empty<IIncidentReporter>());
    }

    /// <summary>
    /// Configures and enables N+1 query detection for the DbContext, logging through <paramref name="loggerFactory"/>
    /// and reporting every detected incident to each of <paramref name="reporters"/>.
    /// </summary>
    /// <param name="builder">The DbContextOptionsBuilder to configure.</param>
    /// <param name="configure">Optional action to configure NPlusOneGuardOptions.</param>
    /// <param name="loggerFactory">Optional factory used to create the guard's logger. When <see langword="null"/>, nothing is logged.</param>
    /// <param name="reporters">Reporters that receive each incident. A reporter that throws is logged and skipped; the others still run.</param>
    /// <returns>The configured DbContextOptionsBuilder.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="builder"/> or <paramref name="reporters"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="reporters"/> contains a <see langword="null"/> entry.</exception>
    public static DbContextOptionsBuilder UseNPlusOneGuard(
        this DbContextOptionsBuilder builder,
        Action<NPlusOneGuardOptions>? configure = null,
        ILoggerFactory? loggerFactory = null,
        params IIncidentReporter[] reporters)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(reporters);

        if (Array.IndexOf(reporters, null) >= 0)
        {
            throw new ArgumentException("Reporters must not contain null entries.", nameof(reporters));
        }

        return AddInterceptor(builder, configure, onDetected: null, loggerFactory, reporters);
    }

    /// <summary>
    /// Configures N+1 query detection from the application's service container. Intended for
    /// <c>AddDbContext((sp, o) => ...)</c>: the <see cref="ILoggerFactory"/> and every registered
    /// <see cref="IIncidentReporter"/> are resolved from <paramref name="serviceProvider"/>.
    /// </summary>
    /// <param name="builder">The DbContextOptionsBuilder to configure.</param>
    /// <param name="serviceProvider">The service provider used to resolve the logger factory and reporters. Missing services are skipped.</param>
    /// <param name="configure">Optional action to configure NPlusOneGuardOptions.</param>
    /// <param name="onDetected">Optional callback invoked when N+1 query is detected, before the registered reporters.</param>
    /// <returns>The configured DbContextOptionsBuilder.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="builder"/> or <paramref name="serviceProvider"/> is <see langword="null"/>.</exception>
    public static DbContextOptionsBuilder UseNPlusOneGuard(
        this DbContextOptionsBuilder builder,
        IServiceProvider serviceProvider,
        Action<NPlusOneGuardOptions>? configure = null,
        Action<NPlusOneIncident>? onDetected = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(serviceProvider);

        var loggerFactory = serviceProvider.GetService(typeof(ILoggerFactory)) as ILoggerFactory;
        var reporters = serviceProvider.GetService(typeof(IEnumerable<IIncidentReporter>)) as IEnumerable<IIncidentReporter>;

        return AddInterceptor(builder, configure, onDetected, loggerFactory, reporters?.ToArray() ?? Array.Empty<IIncidentReporter>());
    }

    private static DbContextOptionsBuilder AddInterceptor(
        DbContextOptionsBuilder builder,
        Action<NPlusOneGuardOptions>? configure,
        Action<NPlusOneIncident>? onDetected,
        ILoggerFactory? loggerFactory,
        IReadOnlyList<IIncidentReporter> reporters)
    {
        var options = new NPlusOneGuardOptions();
        configure?.Invoke(options);

        ILogger? logger = loggerFactory?.CreateLogger<NPlusOneGuardInterceptor>();
        var fanOut = NPlusOneReporterFanOut.Create(reporters, logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        Action<NPlusOneIncident>? callback = onDetected;
        if (fanOut is not null)
        {
            callback = onDetected is null
                ? fanOut
                : incident =>
                {
                    onDetected(incident);
                    fanOut(incident);
                };
        }

        var interceptor = new NPlusOneGuardInterceptor(options, callback, logger);
        builder.AddInterceptors(interceptor);

        return builder;
    }
}
