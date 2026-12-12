using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using FluentAssertions;
using Microsoft.Reactive.Testing;
using Zafiro.CSharpFunctionalExtensions;

namespace Zafiro.Tests.CSharpFunctionalExtensions;

public class ResultTests
{
    [Fact]
    public void SelectMany()
    {
        var p = Observable.Return(Result.Success(1));
        var q = Observable.Return(Result.Success("a"));

        var r = from a in p from b in q select a + b;

        var notifications = new NotificationBuilder<Result<string>>()
            .OnNext("1a", 0)
            .OnCompleted(0)
            .Build();

        var subject = new TestScheduler().CreateObserver<Result<string>>();
        r.Subscribe(subject);

        subject.Messages.Should().BeEquivalentTo(notifications);
    }

    [Fact]
    public async Task Result_and_Maybe_combine_tasks()
    {
        var a = Task.FromResult(Result.Success(Maybe.From(1)));
        var c = await a.Bind(x => Task.FromResult(Result.Success(Maybe.From(x + 1))));

        c.IsSuccess.Should().BeTrue();
        c.Value.HasValue.Should().BeTrue();
        c.Value.Value.Should().Be(2);
    }

    [Fact]
    public void ToResult_releases_its_source_before_it_emits_the_failure()
    {
        var chunks = new Subject<int>();
        var released = false;
        var source = Observable.Create<int>(observer =>
        {
            var subscription = chunks.Subscribe(observer);
            return () =>
            {
                subscription.Dispose();
                released = true;
            };
        });
        var releasedWhenEmitted = new List<bool>();
        var results = new List<Result<int>>();
        using var reading = source.ToResult().Subscribe(result =>
        {
            releasedWhenEmitted.Add(released);
            results.Add(result);
        });

        chunks.OnNext(1);
        chunks.OnError(new InvalidOperationException("boom"));

        results.Should().HaveCount(2);
        results[0].Value.Should().Be(1);
        results[1].Error.Should().Be("boom");
        releasedWhenEmitted.Should().Equal(false, true);
    }
}
