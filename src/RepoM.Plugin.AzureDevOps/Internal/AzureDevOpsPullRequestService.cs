namespace RepoM.Plugin.AzureDevOps.Internal;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.TeamFoundation.SourceControl.WebApi;
using Microsoft.VisualStudio.Services.Common;
using Microsoft.VisualStudio.Services.WebApi;
using Newtonsoft.Json;
using RepoM.Api.IO;
using RepoM.Core.Plugin.Repository;

internal sealed class AzureDevOpsPullRequestService : IAzureDevOpsPullRequestService, IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly IAzureDevopsConfiguration _configuration;
    private readonly ILogger _logger;
    private readonly VssConnection? _connection;
    private GitHttpClient? _azureDevopsGitClient;
    private static readonly IReadOnlyList<PullRequest> _emptyList = [];

    private Timer? _updateTimer1;
    private Timer? _updateTimer2;
    private readonly SemaphoreSlim _projectsRefresh = new(1, 1);
    private readonly SemaphoreSlim _pullRequestsRefresh = new(1, 1);
    private readonly ConcurrentDictionary<string, Guid> _repositoryDirectoryDevOpsRepoIdMapping = new();
    private readonly ConcurrentDictionary<string, PullRequest[]> _pullRequestsPerProject = new();
    private readonly ConcurrentDictionary<string, GitRepository[]> _gitRepositoriesPerProject = new();

    public AzureDevOpsPullRequestService(IAzureDevopsConfiguration configuration, ILogger logger)
    {
        _httpClient = new();
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (!string.IsNullOrWhiteSpace(configuration.DefaultProjectId))
        {
            _gitRepositoriesPerProject.TryAdd(configuration.DefaultProjectId, []);
            _pullRequestsPerProject.TryAdd(configuration.DefaultProjectId, []);
        }

        try
        {
            if (string.IsNullOrEmpty(configuration.AzureDevOpsPersonalAccessToken))
            {
                _logger.LogInformation("No Azure configuration present. Module will not be enabled.");
            }
            else
            {
                _connection = new VssConnection(
                    _configuration.AzureDevOpsBaseUrl,
                    new VssBasicCredential(string.Empty, _configuration.AzureDevOpsPersonalAccessToken));
                _httpClient.BaseAddress = _configuration.AzureDevOpsBaseUrl;
                _httpClient.DefaultRequestHeaders.Accept.Add(new("application/json"));
                _httpClient.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(Encoding.ASCII.GetBytes($":{_configuration.AzureDevOpsPersonalAccessToken}")));
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not connect to Vss. Module will not be enabled.");
        }
    }

    public Task InitializeAsync()
    {
        if (_connection == null)
        {
            _logger.LogWarning("No connection was established to Vss. No need to initialize.");
            return Task.CompletedTask;
        }

        var key = _configuration.AzureDevOpsPersonalAccessToken;
        if (string.IsNullOrWhiteSpace(key))
        {
            _logger.LogInformation("'{Property}' was null or empty. Module will not be enabled.", nameof(_configuration.AzureDevOpsPersonalAccessToken));
            return Task.CompletedTask;
        }

        try
        {
            _azureDevopsGitClient = _connection.GetClient<GitHttpClient>();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not retrieve GitHttpClient from connection.");
            return Task.CompletedTask;
        }

        _updateTimer1 = new Timer(async _ => await UpdatePullRequests(_azureDevopsGitClient), null, TimeSpan.FromSeconds(5), _configuration.IntervalUpdatePullRequests);
        _updateTimer2 = new Timer(async _ => await UpdateProjectsAsync(_azureDevopsGitClient), null, TimeSpan.FromSeconds(7), _configuration.IntervalUpdateProjects);

        return Task.CompletedTask;
    }

    public Task RefreshAsync()
    {
        GitHttpClient? client = _azureDevopsGitClient;
        if (client == null)
        {
            _logger.LogDebug("Azure DevOps refresh skipped because the client is not initialized.");
            return Task.CompletedTask;
        }

        return RefreshAsync(client);
    }

    internal Task RefreshAsync(GitHttpClient client) => Task.WhenAll(UpdateProjectsAsync(client), UpdatePullRequests(client));

    public async Task CreatePullRequestWithAutoCompleteAsync(IRepository repository, string projectId, List<string> reviewersIds, string toBranch, int mergeStrategy, string? title = null, bool isDraft = false, bool includeWorkItems = true, bool openInBrowser = false, bool deleteSourceBranch = true, bool transitionWorkItems = true, CancellationToken cancellationToken = default)
    {
        GitPullRequest? pr = await CreatePullRequestInternalAsync(repository, projectId, reviewersIds, toBranch, title, isDraft, includeWorkItems, cancellationToken);

        if (pr == null)
        {
            return;
        }

        Guid repoId = FindRepositoryGuid(repository);

        GitPullRequest prBody = new()
        {
            AutoCompleteSetBy = pr.CreatedBy,
            CompletionOptions = new()
            {
                DeleteSourceBranch = deleteSourceBranch,
                MergeStrategy = (GitPullRequestMergeStrategy)mergeStrategy,
                TransitionWorkItems = transitionWorkItems,
                MergeCommitMessage = $"Merged PR {pr.PullRequestId}: {pr.Title}",
            },
        };

        var prBodyJson = JsonConvert.SerializeObject(prBody);
        StringContent httpContent = new(prBodyJson, new MediaTypeHeaderValue("application/json"));
        HttpResponseMessage response = await _httpClient.PatchAsync($"{projectId}/_apis/git/repositories/{repoId}/pullrequests/{pr.PullRequestId}?api-version=7.0", httpContent, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var content = await response.Content.ReadAsStringAsync(CancellationToken.None);
            _logger.LogError("PR creation went wrong with following response: {Message}", content);
            throw new HttpRequestException(content, null, response.StatusCode);
        }

        if (openInBrowser)
        {
            ProcessHelper.StartProcess(CreatePullRequestUrl(pr.Repository.WebUrl, pr.PullRequestId), string.Empty, _logger);
        }
    }

    public async Task CreatePullRequestAsync(IRepository repository, string projectId, List<string> reviewersIds, string toBranch, string? title = null, bool isDraft = false, bool includeWorkItems = true, bool openInBrowser = false, CancellationToken cancellationToken = default)
    {
        GitPullRequest? pr = await CreatePullRequestInternalAsync(repository, projectId, reviewersIds, toBranch, title, isDraft, includeWorkItems, cancellationToken);

        if (pr == null)
        {
            return;
        }

        if (openInBrowser)
        {
            ProcessHelper.StartProcess(CreatePullRequestUrl(pr.Repository.WebUrl, pr.PullRequestId), string.Empty, _logger);
        }
    }

    private async Task<GitPullRequest?> CreatePullRequestInternalAsync(IRepository repository, string projectId, List<string> reviewersIds, string toBranch, string? title = null, bool isDraft = false, bool includeWorkItems = true, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            title = repository.CurrentBranch[(repository.CurrentBranch.IndexOf('/') + 1)..];
        }

        Guid repoId = FindRepositoryGuid(repository);

        if (repoId == Guid.Empty)
        {
            repoId = await FindRepositoryGuidByProjectId(repository, projectId, cancellationToken);
        }

        ResourceRef[] workItems = [];

        if (includeWorkItems)
        {
            IEnumerable<string> commitMessages = CommitMessageExtractor.GetCommitMessagesUntilBranch(repository, toBranch, _logger);

            workItems = WorkItemExtractor
                      .GetDistinctWorkItemsFromCommitMessages(commitMessages)
                      .Select(workItem => new ResourceRef { Id = workItem, })
                      .ToArray();
        }

        GitPullRequest prBody = new()
        {
            Title = title,
            IsDraft = isDraft,
            SourceRefName = $"refs/heads/{repository.CurrentBranch}",
            TargetRefName = $"refs/heads/{toBranch}",
            Reviewers = reviewersIds
                .Distinct()
                .Select(reviewerId =>
                    new IdentityRefWithVote()
                    {
                        Id = reviewerId,
                    })
                .ToArray(),
            SupportsIterations = true,
            WorkItemRefs = workItems,
        };

        var prBodyJson = JsonConvert.SerializeObject(prBody);
        StringContent httpContent = new(prBodyJson, new MediaTypeHeaderValue("application/json"));
        HttpResponseMessage response = await _httpClient.PostAsync($"{projectId}/_apis/git/repositories/{repoId}/pullrequests?api-version=7.0", httpContent, cancellationToken);
        var responseContent = await response.Content.ReadAsStringAsync(cancellationToken) ?? throw new Exception("Invalid return type");

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogError("PR creation went wrong with following response: {Message}", responseContent);
            throw new HttpRequestException(responseContent, null, response.StatusCode);
        }

        GitPullRequest? result = JsonConvert.DeserializeObject<GitPullRequest>(responseContent);

        if (result == null)
        {
            _logger.LogWarning("Could not Deserialize as {Type}.", nameof(GetPullRequests));
        }

        return result;
    }

    public int CountPullRequests(IRepository repository)
    {
        var repoIdGuid = ResolveRepositoryGuidFromCache(repository, null);

        if (repoIdGuid == Guid.Empty)
        {
            return 0;
        }

        var result =  _pullRequestsPerProject.Values.Sum(prs => prs.Count(x => x.RepositoryId.Equals(repoIdGuid)));
        if (result > 0)
        {
            return result;
        }

        return 0;
    }

    public IReadOnlyList<PullRequest> GetPullRequests(IRepository repository, string projectId, string? repoId)
    {
        RegisterProjectId(projectId);
        if (_gitRepositoriesPerProject.IsEmpty)
        {
            _ = UpdateProjectsAsync(_azureDevopsGitClient, waitForCurrent: true);
        }

        if (_azureDevopsGitClient == null)
        {
            return _emptyList;
        }

        Guid repoIdGuid = ResolveRepositoryGuidFromCache(repository, repoId);

        if (repoIdGuid == Guid.Empty)
        {
            return _emptyList;
        }

        if (_pullRequestsPerProject.TryGetValue(projectId, out PullRequest[]? projectPrs) && projectPrs.Length > 0)
        {
            _logger.LogTrace("Returning pull requests from cache.");
            return projectPrs.Where(x => x.RepositoryId.Equals(repoIdGuid)).ToArray();
        }

        _logger.LogTrace("No cache available for PRs");
        return _emptyList;
    }

    public void Dispose()
    {
        _updateTimer1?.Dispose();
        _updateTimer2?.Dispose();
        _azureDevopsGitClient?.Dispose();
        _connection?.Dispose();
    }

    private void RegisterProjectId(string? projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return;
        }

        if (!_gitRepositoriesPerProject.ContainsKey(projectId))
        {
            _gitRepositoriesPerProject.AddOrUpdate(projectId, _ => [], (_, gitRepositories) => gitRepositories);
            _ = UpdateProjectsAsync(_azureDevopsGitClient, waitForCurrent: true);
        }

        if (!_pullRequestsPerProject.ContainsKey(projectId))
        {
            _pullRequestsPerProject.AddOrUpdate(projectId, _ => [], (_, prs) => prs);
            _ = UpdatePullRequests(_azureDevopsGitClient, waitForCurrent: true);
        }
    }

    internal async Task UpdateProjectsAsync(GitHttpClient? gitClient, bool waitForCurrent = false)
    {
        if (waitForCurrent)
        {
            await _projectsRefresh.WaitAsync().ConfigureAwait(false);
        }
        else if (!await _projectsRefresh.WaitAsync(0).ConfigureAwait(false))
        {
            _logger.LogDebug("Azure DevOps repository refresh skipped because one is already running.");
            return;
        }

        try
        {
            await UpdateProjectsCoreAsync(gitClient).ConfigureAwait(false);
        }
        finally
        {
            _projectsRefresh.Release();
        }
    }

    private async Task UpdateProjectsCoreAsync(GitHttpClient? gitClient)
    {
        var projectIds = _gitRepositoriesPerProject.Keys.ToArray();

        if (projectIds.Length == 0)
        {
            _logger.LogWarning("No projects for grabbing repositories.");
            return;
        }

        if (gitClient == null)
        {
            _logger.LogWarning("GitClient is null, Cannot Update projects.");
            return;
        }

        foreach (var projectId in projectIds)
        {
            try
            {
                List<GitRepository>? repositories = null;
                try
                {
                    _logger.LogInformation("Grabbing repositories for project {ProjectId}.", projectId);
                    repositories = await gitClient.GetRepositoriesAsync(projectId, includeLinks: true, includeAllUrls: true, includeHidden: true);
                }
                catch (Microsoft.TeamFoundation.Core.WebApi.ProjectDoesNotExistException e)
                {
                    _logger.LogWarning(e, "Project does not exist (projectId {ProjectId})", projectId);
                }
                catch (Exception e)
                {
                    _logger.LogWarning(e, "Unable to Get repositories from client ({ProjectId}).", projectId);
                }

                if (repositories == null || repositories.Count == 0)
                {
                    _logger.LogInformation("No repositories found for project {ProjectId}.", projectId);
                    _gitRepositoriesPerProject.AddOrUpdate(projectId, _ => [], (_, _) => []);
                    continue;
                }

                _logger.LogInformation("Updating repositories {Count}", repositories.Count);
                _gitRepositoriesPerProject.AddOrUpdate(projectId, _ => [.. repositories,], (_, _) => [.. repositories,]);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Could not fetch repositories for project {ProjectId}. {Message}", projectId, e.Message);
                _gitRepositoriesPerProject.AddOrUpdate(projectId, _ => [], (_, _) => []);
            }
        }
    }

    internal async Task UpdatePullRequests(GitHttpClient? gitClient, bool waitForCurrent = false)
    {
        if (waitForCurrent)
        {
            await _pullRequestsRefresh.WaitAsync().ConfigureAwait(false);
        }
        else if (!await _pullRequestsRefresh.WaitAsync(0).ConfigureAwait(false))
        {
            _logger.LogDebug("Azure DevOps pull request refresh skipped because one is already running.");
            return;
        }

        try
        {
            await UpdatePullRequestsCoreAsync(gitClient).ConfigureAwait(false);
        }
        finally
        {
            _pullRequestsRefresh.Release();
        }
    }

    private async Task UpdatePullRequestsCoreAsync(GitHttpClient? gitClient)
    {
        var projectIds = _pullRequestsPerProject.Keys.ToArray();

        if (projectIds.Length == 0)
        {
            _logger.LogWarning("No projects for grabbing PRs.");
            return;
        }

        if (gitClient == null)
        {
            _logger.LogWarning("GitClient is null, Cannot Update pull requests.");
            return;
        }

        _logger.LogInformation("Starting Azure DevOps pull request refresh for {ProjectCount} projects.", projectIds.Length);

        foreach (var projectId in projectIds)
        {
            try
            {
                _logger.LogInformation("Grabbing PRs for project {ProjectId}.", projectId);

                List<GitPullRequest> result = await gitClient.GetPullRequestsByProjectAsync(
                    projectId,
                    new GitPullRequestSearchCriteria
                    {
                        Status = PullRequestStatus.Active,
                        IncludeLinks = true,
                    });

                if (result.Count == 0)
                {
                    _pullRequestsPerProject.AddOrUpdate(projectId, _ => [], (_, _) => []);
                    _logger.LogInformation("Cached {PullRequestCount} open Azure DevOps pull requests for project {ProjectId}.", 0, projectId);
                    continue;
                }

                _gitRepositoriesPerProject.TryGetValue(projectId, out GitRepository[]? repos);

                PullRequest[] pullRequests = result
                                             .Select(pr => new PullRequest(
                                                 pr.Repository.Id,
                                                 pr.Title,
                                                 CreatePullRequestUrl(repos?.SingleOrDefault(r => r.Id == pr.Repository.Id) ?? pr.Repository, pr)))
                                             .ToArray();
                _pullRequestsPerProject.AddOrUpdate(projectId, _ => pullRequests, (_, _) => pullRequests);
                _logger.LogInformation("Cached {PullRequestCount} open Azure DevOps pull requests for project {ProjectId}.", pullRequests.Length, projectId);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Could not fetch pull requests for project {Project}. {Message}", projectId, e.Message);
                _pullRequestsPerProject.AddOrUpdate(projectId, _ => [], (_, _) => []);
            }
        }
    }

    private async Task<Guid> FindRepositoryGuidByProjectId(IRepository repository, string projectId, CancellationToken cancellationToken)
    {
        try
        {
            if (_azureDevopsGitClient != null)
            {
                // yes it is possible due to a race condition that the _gitClient is null when executing this request.
                // don't care for now as we catch the exceptions.
                List<GitRepository> repos = await _azureDevopsGitClient.GetRepositoriesAsync(projectId, includeLinks: true, includeAllUrls: true, includeHidden: true, cancellationToken: cancellationToken);

                _gitRepositoriesPerProject[projectId] = [.. repos];
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Microsoft.TeamFoundation.Core.WebApi.ProjectDoesNotExistException e)
        {
            _logger.LogWarning(e, "Project does not exist (repository: {RepositoryName} projectId {ProjectId})", repository.Name, projectId);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Unable to Get repositories from client ({ProjectId}).", projectId);
        }

        return FindRepositoryGuid(repository);
    }

    private Guid ResolveRepositoryGuidFromCache(IRepository repository, string? repoId)
    {
        Guid repoIdGuid = Guid.Empty;

        if (!string.IsNullOrWhiteSpace(repoId))
        {
            _ = Guid.TryParse(repoId, out repoIdGuid);
        }

        if (repoIdGuid == Guid.Empty)
        {
            _ = _repositoryDirectoryDevOpsRepoIdMapping.TryGetValue(repository.SafePath, out repoIdGuid);
        }

        if (repoIdGuid == Guid.Empty)
        {
            repoIdGuid = FindRepositoryGuid(repository);

            if (repoIdGuid != Guid.Empty)
            {
                _repositoryDirectoryDevOpsRepoIdMapping.AddOrUpdate(repository.SafePath, _ => repoIdGuid, (_, _) => repoIdGuid);
            }
        }

        return repoIdGuid;
    }

    private Guid FindRepositoryGuid(IRepository repository)
    {
        var origin = repository.Remotes.FirstOrDefault(x => x.Key.Equals("origin", StringComparison.OrdinalIgnoreCase));
        var searchRepoUrl = NormalizeCloneUrl(origin?.Url);

        if (string.IsNullOrEmpty(searchRepoUrl))
        {
            return Guid.Empty;
        }

        var selectedRepos = _gitRepositoriesPerProject.Values.SelectMany(repos => repos)
            .Where(repo => Matches(repo.RemoteUrl) || Matches(repo.SshUrl) || repo.ValidRemoteUrls?.Any(Matches) == true)
            .Select(repo => repo.Id)
            .Distinct()
            .Take(2)
            .ToArray();

        if (selectedRepos.Length == 0)
        {
            return Guid.Empty;
        }

        if (selectedRepos.Length > 1)
        {
            _logger.LogWarning("Multiple Azure DevOps repositories match the origin of {RepositoryName}.", repository.Name);
            return Guid.Empty;
        }

        return selectedRepos[0];

        bool Matches(string? candidate) => searchRepoUrl.Equals(NormalizeCloneUrl(candidate), StringComparison.OrdinalIgnoreCase);
    }

    private static string CreatePullRequestUrl(GitRepository repo, GitPullRequest pr)
    {
        return CreatePullRequestUrl(repo.WebUrl, pr.PullRequestId);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string CreatePullRequestUrl(string webUrl, int prId)
    {
        return $"{webUrl}/pullrequest/{prId}";
    }

    private static string? NormalizeCloneUrl(string? url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme is "https" or "http")
        {
            return uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.Path, UriFormat.UriEscaped).TrimEnd('/');
        }

        return url?.TrimEnd('/');
    }
}
