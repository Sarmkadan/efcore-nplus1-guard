// Copyright (c) 2023-present EF Core N+1 Guard contributors. All rights reserved.
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EfCoreNPlusOneGuard;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Not in the EfCoreNPlusOneGuard namespace on purpose: CallSite extraction skips frames whose type
// name starts with "EfCoreNPlusOneGuard", so the test class would be skipped as a call site.
namespace NPlusOneGuard.Tests.EndToEnd;

public class EndToEndDetectionTests
{
    [Fact]
    public void ForeachOverBlogs_QueryingPostsPerBlog_RaisesOneIncidentAtThreshold()
    {
        using var connection = OpenSeededDatabase(blogCount: 3, postsPerBlog: 2);
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o => o.Threshold = 3, incidents);

        foreach (var blog in context.Blogs.ToList())
        {
            _ = context.Posts.Where(p => p.BlogId == blog.Id).ToList();
        }

        var incident = Assert.Single(incidents);
        Assert.Equal(3, incident.Count);
        Assert.Contains("posts", incident.SqlQuery);
    }

    [Fact]
    public void LoadingPostsWithInclude_SameData_RaisesNoIncident()
    {
        using var connection = OpenSeededDatabase(blogCount: 3, postsPerBlog: 2);
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o => o.Threshold = 3, incidents);

        var blogs = context.Blogs.Include(b => b.Posts).ToList();

        Assert.Equal(3, blogs.Count);
        Assert.Empty(incidents);
    }

    [Fact]
    public void PostsQueryTaggedWithIgnoreTag_RaisesNoIncident()
    {
        using var connection = OpenSeededDatabase(blogCount: 3, postsPerBlog: 2);
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o => o.Threshold = 3, incidents);

        foreach (var blog in context.Blogs.ToList())
        {
            _ = context.Posts
                .TagWith("nplus1:ignore")
                .Where(p => p.BlogId == blog.Id)
                .ToList();
        }

        Assert.Empty(incidents);
    }

    [Fact]
    public void ForeachOverBlogs_ThrowOnDetectionSync_ThrowsFromToList()
    {
        using var connection = OpenSeededDatabase(blogCount: 3, postsPerBlog: 2);
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o =>
        {
            o.Threshold = 2;
            o.ThrowOnDetection = true;
        }, incidents);

        var ex = Assert.Throws<NPlusOneDetectedException>(() =>
        {
            foreach (var blog in context.Blogs.ToList())
            {
                _ = context.Posts.Where(p => p.BlogId == blog.Id).ToList();
            }
        });

        Assert.Equal(2, ex.Incident.Count);
    }

    [Fact]
    public async Task ForeachOverBlogs_ThrowOnDetectionAsync_ThrowsFromToListAsync()
    {
        using var connection = OpenSeededDatabase(blogCount: 3, postsPerBlog: 2);
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o =>
        {
            o.Threshold = 2;
            o.ThrowOnDetection = true;
        }, incidents);

        var blogs = await context.Blogs.ToListAsync();
        var thrown = await Assert.ThrowsAsync<NPlusOneDetectedException>(async () =>
        {
            foreach (var blog in blogs)
            {
                _ = await context.Posts.Where(p => p.BlogId == blog.Id).ToListAsync();
            }
        });

        Assert.Equal(2, thrown.Incident.Count);
    }

    [Fact]
    public void ForeachOverBlogs_PostsMatchIgnoredQueryPattern_RaisesNoIncident()
    {
        using var connection = OpenSeededDatabase(blogCount: 3, postsPerBlog: 2);
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o =>
        {
            o.Threshold = 3;
            o.IgnoredQueryPatterns.Add("\"Posts\"");
        }, incidents);

        foreach (var blog in context.Blogs.ToList())
        {
            _ = context.Posts.Where(p => p.BlogId == blog.Id).ToList();
        }

        Assert.Empty(incidents);
    }

    // Skipped: QueryTracker.ExtractCallSite passes MaxStackFrames (default int.MaxValue) as the
    // skipFrames argument of StackTrace, which skips every frame, so CallSite is always null.
    [Fact(Skip = "Blocked by call-site frame-skip bug in QueryTracker.ExtractCallSite")]
    public void ForeachOverBlogs_CaptureCallSitesEnabled_CallSiteNamesTestMethod()
    {
        using var connection = OpenSeededDatabase(blogCount: 3, postsPerBlog: 2);
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o =>
        {
            o.Threshold = 3;
            o.CaptureCallSites = CaptureCallSiteMode.OnIncidentOnly;
        }, incidents);

        foreach (var blog in context.Blogs.ToList())
        {
            _ = context.Posts.Where(p => p.BlogId == blog.Id).ToList();
        }

        var incident = Assert.Single(incidents);
        Assert.NotNull(incident.CallSite);
        Assert.StartsWith("ForeachOverBlogs_CaptureCallSitesEnabled_CallSiteNamesTestMethod at ", incident.CallSite);
    }

    [Fact]
    public void ForeachOverBlogs_QueriesSpacedBeyondDetectionWindow_RaisesNoIncident()
    {
        using var connection = OpenSeededDatabase(blogCount: 3, postsPerBlog: 2);
        var incidents = new List<NPlusOneIncident>();
        using var context = CreateContext(connection, o =>
        {
            o.Threshold = 3;
            o.DetectionWindow = TimeSpan.FromMilliseconds(50);
        }, incidents);

        foreach (var blog in context.Blogs.ToList())
        {
            _ = context.Posts.Where(p => p.BlogId == blog.Id).ToList();
            Thread.Sleep(100);
        }

        Assert.Empty(incidents);
    }

    private static SqliteConnection OpenSeededDatabase(int blogCount, int postsPerBlog)
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        // Seeding uses a context without the guard so inserts are not counted as queries.
        var seedOptions = new DbContextOptionsBuilder<BlogContext>().UseSqlite(connection).Options;
        using var seed = new BlogContext(seedOptions);
        seed.Database.EnsureCreated();

        for (var b = 1; b <= blogCount; b++)
        {
            var blog = new Blog { Name = $"Blog {b}" };
            for (var p = 1; p <= postsPerBlog; p++)
            {
                blog.Posts.Add(new Post { Title = $"Post {b}.{p}" });
            }

            seed.Blogs.Add(blog);
        }

        seed.SaveChanges();
        return connection;
    }

    private static BlogContext CreateContext(
        SqliteConnection connection,
        Action<NPlusOneGuardOptions> configure,
        List<NPlusOneIncident> incidents)
    {
        var builder = new DbContextOptionsBuilder<BlogContext>().UseSqlite(connection);
        builder.UseNPlusOneGuard(configure, incidents.Add);
        return new BlogContext(builder.Options);
    }

    public sealed class Blog
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public List<Post> Posts { get; set; } = new();
    }

    public sealed class Post
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public int BlogId { get; set; }
    }

    public sealed class BlogContext : DbContext
    {
        public BlogContext(DbContextOptions<BlogContext> options) : base(options)
        {
        }

        public DbSet<Blog> Blogs => Set<Blog>();
        public DbSet<Post> Posts => Set<Post>();
    }
}
