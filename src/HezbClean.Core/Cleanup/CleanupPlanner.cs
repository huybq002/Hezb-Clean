using System.IO;
using HezbClean.Core.Models;
using HezbClean.Core.Rules;

namespace HezbClean.Core.Cleanup;

public static class CleanupPlanner
{
    public static IReadOnlyList<CleanupAction> CreateActions(
        IEnumerable<ScanCategory> categories,
        bool isPreview,
        RuleCatalog rules)
        => CreateActions(categories, isPreview, rules, null);

    public static IReadOnlyList<CleanupAction> CreateActions(
        IEnumerable<ScanCategory> categories,
        bool isPreview,
        RuleCatalog rules,
        string? moveDestinationRoot)
    {
        var actions = new List<CleanupAction>();

        foreach (var category in categories)
        {
            if (category.Id.StartsWith("store:", StringComparison.OrdinalIgnoreCase))
            {
                var packageName = category.Tags?.FirstOrDefault() ?? category.Id["store:".Length..];
                actions.Add(new CleanupAction(
                    $"un-{Guid.NewGuid():N}",
                    category.Id,
                    category.NameKey,
                    "Act.UninstallStore.Detail",
                    category.SizeBytes,
                    SafetyLevel.Caution,
                    false,
                    "uninstall-store",
                    new[] { "Warn.Uninstall" },
                    isPreview,
                    new[] { packageName },
                    packageName));
                continue;
            }

            if (category.Id.StartsWith("win32:", StringComparison.OrdinalIgnoreCase))
            {
                var command = category.Tags?.FirstOrDefault();
                actions.Add(new CleanupAction(
                    $"un-{Guid.NewGuid():N}",
                    category.Id,
                    category.NameKey,
                    "Act.UninstallWin32.Detail",
                    category.SizeBytes,
                    SafetyLevel.Caution,
                    category.RequiresAdmin,
                    "uninstall-win32",
                    new[] { "Warn.Uninstall" },
                    isPreview,
                    new[] { category.NameKey },
                    command));
                continue;
            }

            if (IsDriveFolderCategory(category.Id))
            {
                if (string.IsNullOrWhiteSpace(moveDestinationRoot))
                {
                    continue;
                }

                if (CreateMoveAction(category, category.Path, category.SizeBytes, isPreview, moveDestinationRoot, rules)
                    is { } moveAction)
                {
                    actions.Add(moveAction);
                }

                continue;
            }

            var rule = rules.GetRule(category.Id);
            if (rule is null)
            {
                continue;
            }

            actions.Add(new CleanupAction(
                rule.CategoryId,
                rule.CategoryId,
                rule.ActionTitleKey,
                rule.ActionDetailKey,
                category.SizeBytes,
                rule.Safety,
                rule.RequiresAdmin,
                rule.RequiresAdmin ? "admin" : "delete",
                rule.WarningKeys,
                isPreview));
        }

        return actions;
    }

    public static bool IsDriveFolderCategory(string categoryId)
        => categoryId.StartsWith("drive:", StringComparison.OrdinalIgnoreCase);

    public static bool IsTargetAllowed(string categoryId, string target, RuleCatalog rules)
        => CreateTargetFilter(categoryId, rules)(target);

    /// <summary>
    /// Builds a reusable "is this target allowed" check for one category. The
    /// rule's roots are expanded (disk I/O, wildcard enumeration) and normalized
    /// once, on first use, instead of once per checked target.
    /// </summary>
    public static Func<string, bool> CreateTargetFilter(string categoryId, RuleCatalog rules)
    {
        if (IsDriveFolderCategory(categoryId))
        {
            return target => !SafetyGuards.IsProtectedPath(target);
        }

        var rule = rules.GetRule(categoryId);
        if (rule is null)
        {
            return _ => false;
        }

        List<string>? normalizedRoots = null;
        return target =>
        {
            if (string.IsNullOrWhiteSpace(target) || SafetyGuards.IsProtectedPath(target))
            {
                return false;
            }

            var full = NormalizePath(target);
            if (full is null)
            {
                return false;
            }

            normalizedRoots ??= rules.ExpandRoots(rule)
                .Select(NormalizePath)
                .Where(root => root is not null)
                .Select(root => root!)
                .ToList();

            foreach (var root in normalizedRoots)
            {
                if (full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        };
    }

    public static CleanupAction? CreateTargetAction(
        ScanCategory category,
        string target,
        long sizeBytes,
        bool isPreview,
        RuleCatalog rules)
    {
        // Drive-folder categories have no catalog rule and can never be deleted;
        // they are only moved (see CreateMoveAction).
        if (IsDriveFolderCategory(category.Id))
        {
            return null;
        }

        if (!IsTargetAllowed(category.Id, target, rules))
        {
            return null;
        }

        var rule = rules.GetRule(category.Id)!;
        return new CleanupAction(
            $"item-{Guid.NewGuid():N}",
            category.Id,
            target,
            "Act.Target.Detail",
            sizeBytes,
            rule.Safety,
            false,
            "delete",
            rule.WarningKeys,
            isPreview,
            new[] { target });
    }

    public static CleanupAction? CreateMoveAction(
        ScanCategory category,
        string target,
        long sizeBytes,
        bool isPreview,
        string destinationRoot,
        RuleCatalog rules)
    {
        // Drive-folder categories ("drive:name") have no catalog rule but are
        // exactly the move targets this action exists for. Regular categories
        // may also be moved (from the detail view), so both paths share it.
        if (string.IsNullOrWhiteSpace(target) ||
            string.IsNullOrWhiteSpace(destinationRoot) ||
            SafetyGuards.IsProtectedPath(target))
        {
            return null;
        }

        return new CleanupAction(
            $"move-{Guid.NewGuid():N}",
            category.Id,
            target,
            "Act.Move.Detail",
            sizeBytes,
            SafetyLevel.Caution,
            false,
            "move",
            new[] { "Warn.Move" },
            isPreview,
            new[] { target },
            destinationRoot);
    }

    public static CleanupAction? CreateAppItemAction(ScanItem item, bool isPreview)
    {
        var tag = item.Tags?.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        if (tag.StartsWith("store:", StringComparison.OrdinalIgnoreCase))
        {
            var packageName = tag["store:".Length..];
            return new CleanupAction(
                $"un-{Guid.NewGuid():N}",
                "apps",
                item.Name,
                "Act.UninstallStore.Detail",
                item.SizeBytes,
                SafetyLevel.Caution,
                false,
                "uninstall-store",
                new[] { "Warn.Uninstall" },
                isPreview,
                new[] { packageName },
                packageName);
        }

        if (tag.StartsWith("win32:", StringComparison.OrdinalIgnoreCase))
        {
            var command = tag["win32:".Length..];
            return new CleanupAction(
                $"un-{Guid.NewGuid():N}",
                "apps",
                item.Name,
                "Act.UninstallWin32.Detail",
                item.SizeBytes,
                SafetyLevel.Caution,
                false,
                "uninstall-win32",
                new[] { "Warn.Uninstall" },
                isPreview,
                new[] { item.Name, item.Path },
                command);
        }

        return null;
    }

    private static string? NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return null;
        }
    }
}
