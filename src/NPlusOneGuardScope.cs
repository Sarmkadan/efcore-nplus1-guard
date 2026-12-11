// Copyright (c) 2023-present EF Core N+1 Guard contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

#nullable enable

using System;
using System.Collections.Generic;
using System.Threading;

namespace EfCoreNPlusOneGuard;

/// <summary>
/// Opt-in ambient scope that isolates N+1 counting to one logical unit of work, such as one HTTP request.
/// </summary>
/// <remarks>
/// While a scope is active on the current asynchronous flow, <see cref="QueryTracker"/> counts repeated
/// queries separately per scope, so identical queries issued by concurrent requests do not add up to a
/// false N+1 incident. With no active scope, counting stays global to the interceptor.
/// </remarks>
public static class NPlusOneGuardScope
{
    private static readonly AsyncLocal<ScopeToken?> _current = new();

    /// <summary>
    /// Opens a scope on the current asynchronous flow. Counts recorded while it is active are kept apart
    /// from other scopes and from the global counts.
    /// </summary>
    /// <param name="name">Optional diagnostic label. It does not affect tracking; scopes with the same name are still isolated.</param>
    /// <returns>
    /// A disposable that ends the scope and discards every count it recorded. Disposing restores the
    /// enclosing scope, if one was active. Dispose it on the same asynchronous flow that created it.
    /// </returns>
    public static IDisposable Begin(string? name = null)
    {
        var scope = new ScopeToken(name, _current.Value);
        _current.Value = scope;
        return scope;
    }

    /// <summary>
    /// Gets the innermost scope active on the current asynchronous flow, or <see langword="null"/> if none is.
    /// </summary>
    internal static ScopeToken? Current => _current.Value;

    /// <summary>
    /// Identity of one <see cref="Begin"/> call. Equality is by reference, so two scopes never share counts.
    /// </summary>
    internal sealed class ScopeToken : IDisposable
    {
        private readonly object _gate = new();
        private readonly ScopeToken? _previous;
        private readonly HashSet<QueryTracker> _trackers = new();
        private bool _disposed;

        internal ScopeToken(string? name, ScopeToken? previous)
        {
            Name = name;
            _previous = previous;
        }

        /// <summary>
        /// Gets the diagnostic label passed to <see cref="Begin"/>.
        /// </summary>
        internal string? Name { get; }

        /// <summary>
        /// Registers <paramref name="tracker"/> as holding counts for this scope, so disposal can clear them.
        /// </summary>
        /// <param name="tracker">The tracker that is about to record a count under this scope.</param>
        /// <returns><see langword="false"/> if this scope has already been disposed and must not record anything.</returns>
        internal bool TryAttach(QueryTracker tracker)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return false;
                }

                _trackers.Add(tracker);
                return true;
            }
        }

        /// <summary>
        /// Ends the scope: discards its counts in every tracker that recorded under it, then restores the enclosing scope.
        /// </summary>
        public void Dispose()
        {
            QueryTracker[] attached;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                attached = _trackers.ToArray();
                _trackers.Clear();
            }

            foreach (var tracker in attached)
            {
                tracker.DropScope(this);
            }

            _current.Value = _previous;
        }
    }
}
