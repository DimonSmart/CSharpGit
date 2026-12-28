namespace CSharpGit.Git.Tests;

public sealed class GitCommandFailureDiagnosticTests
{
    [Fact]
    public void ReportsConflictDiagnosticOnStdoutWhenStderrIsEmpty()
    {
        var failure = GitRepositoryCommandRunner.CreateCommandFailure(
            new GitCommandResult(1, "CONFLICT (content): Merge conflict in settings.txt", string.Empty));
        Assert.Contains("CONFLICT (content)", failure.Message);
        Assert.DoesNotContain("no diagnostic message", failure.Message);
    }

    [Fact]
    public void PrefersStderrOverStdout()
    {
        var failure = GitRepositoryCommandRunner.CreateCommandFailure(
            new GitCommandResult(1, "stdout", "specific error"));
        Assert.Contains("specific error", failure.Message);
        Assert.DoesNotContain("stdout", failure.Message);
    }
}
