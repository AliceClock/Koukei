using System.Linq.Expressions;
using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Koukei.Data;

/// <summary>Translates derived absolute file paths without persisting a second writable location.</summary>
internal sealed class FilePathQueryExpansion : IQueryExpressionInterceptor
{
    internal static readonly FilePathQueryExpansion Instance = new();
    public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData) =>
        new Paths().Visit(queryExpression);

    private sealed class Paths : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression?.Type == typeof(MediaFile) && node.Member.Name is nameof(MediaFile.Path) or nameof(MediaFile.NormalizedPath))
            {
                var file = Visit(node.Expression);
                var normalized = node.Member.Name == nameof(MediaFile.NormalizedPath);
                var root = Expression.Property(file, nameof(MediaFile.StorageRoot));
                return Expression.Add(Expression.Property(root, normalized ? nameof(StorageRoot.NormalizedPath) : nameof(StorageRoot.Path)),
                    Expression.Property(file, normalized ? nameof(MediaFile.NormalizedRelativePath) : nameof(MediaFile.RelativePath)),
                    typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string)])!);
            }
            return base.VisitMember(node);
        }
    }
}
