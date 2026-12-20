using System.Linq.Expressions;
using DfE.CheckPerformanceData.Persistence.Contexts;
using DfE.CheckPerformanceData.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;
using NSubstitute;

namespace DfE.CheckPerformanceData.Application.UnitTests.Notifications;

// A database context whose Subscribers set is empty, so the address-suppression check a send makes
// before it takes any allowance answers "not suppressed" without a database. Only the Contains
// that AddressSuppression ends in is supported; anything else throws so a test cannot quietly
// depend on rows that are not there.
internal static class NoSuppressedSubscribers
{
    public static IPortalDbContext Context()
    {
        var context = Substitute.For<IPortalDbContext>();
        var set = Substitute.For<DbSet<Subscriber>, IQueryable<Subscriber>, IAsyncEnumerable<Subscriber>>();
        ((IQueryable<Subscriber>)set).Provider.Returns(new EmptyProvider());
        ((IQueryable<Subscriber>)set).Expression.Returns(Array.Empty<Subscriber>().AsQueryable().Expression);
        ((IQueryable<Subscriber>)set).ElementType.Returns(typeof(Subscriber));
        context.Subscribers.Returns(set);
        return context;
    }

    private sealed class EmptyProvider : IAsyncQueryProvider
    {
        public IQueryable CreateQuery(Expression expression) => new Query<object>(expression, this);

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new Query<TElement>(expression, this);

        public object Execute(Expression expression) => throw new NotSupportedException();

        public TResult Execute<TResult>(Expression expression) => throw new NotSupportedException();

        public TResult ExecuteAsync<TResult>(Expression expression, CancellationToken cancellationToken = default) =>
            expression is MethodCallExpression { Method.Name: "Contains" }
                ? (TResult)(object)Task.FromResult(false)
                : throw new NotSupportedException($"Unsupported query in the empty-subscribers fake: {expression}");
    }

    private sealed class Query<T>(Expression expression, IQueryProvider provider) : IOrderedQueryable<T>
    {
        public Type ElementType => typeof(T);
        public Expression Expression { get; } = expression;
        public IQueryProvider Provider { get; } = provider;
        public IEnumerator<T> GetEnumerator() => throw new NotSupportedException();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
