using System.Text.RegularExpressions;

namespace Wrenchwell.Tests.Structural;

/// <summary>
/// Run 18 Gate 4 orchestrator review, second and last fix round (head 7426c8b9), structural layer. QA, red first; the Developer fixes afterwards.
/// B  deploy/Caddyfile (http-edge): the /api/* reverse_proxy sends `header_up Host {upstream_hostport}`, the @foreign and @nokey 403 handles stand
///    before /api/*, and a comment line in the block says that gate order is deliberate. (The adapted JSON is checked by
///    scripts/ops/tests/caddy-edge-orch2-r18.test.mjs.)
/// D  RERUN order of the install scripts: images, then migrate with the NEW tools image, then the services roll.
///    AWS (install.sh / install.ps1): a `terraform ... -target` of aws_ecs_task_definition.app["tools"] (plan + apply of that plan, or apply)
///    inside an if on the existing-services check; before it the images are pushed; after it the tools steps (ecs run-task) run; only then the
///    first full (untargeted) terraform apply; and on a first install the tools steps still run after the services apply.
///    Azure (install.sh / install.ps1): after the existing tools job is detected (az containerapp job show|list) and inside an if on it, after the
///    image push, an `az containerapp job update ... --container-name tools --image ...`, then the tools steps (job start), then the phase-2
///    deployment (deployment group create ... deployApps=true); on a first install the tools steps still run after phase 2.
///    The scanners accept the tools steps inline or in a function called from both branches (a call of a function whose body runs the step counts
///    where the call is; nested functions too).
///    docs/install/aws.md and azure.md section 6: one line states images, then migrate (tools), then the services/apps; the old "Then run the tools
///    task/job migrate" after phase 2 is gone.
/// F  StorageMaintenance.RestoreFilesAsync: no catch around the row lookup sets sha to null (that falls into "(no file row)"); a refusal with its own
///    text (database / could not be checked / lookup) exists.
/// G  MobileQuarantineService: exactly ONE /// &lt;summary&gt; block directly above EnforceRateAsync.
/// Every scanner answers its problems (empty = fine) and has planted controls: today's form is reported, a fixed form passes.
/// </summary>
public sealed class Run18Gate4Orch2Tests
{
    private static string RepoRoot => Path.GetDirectoryName(RepoPaths.Backend)!;

    private static string Read(params string[] parts)
    {
        var path = Path.Combine([RepoRoot, .. parts]);
        Assert.True(File.Exists(path), $"{string.Join('/', parts)} exists");
        return Run18RoundR4KitTests.N(File.ReadAllText(path));
    }

    private static string Problems(List<string> p) => p.Count == 0 ? "(none)" : string.Join("; ", p);

    private static string Cut(string l) => l.Trim()[..Math.Min(100, l.Trim().Length)];

    private static int Indent(string l) => l.Length - l.TrimStart().Length;

    /// <summary>The text from the line matching <paramref name="header"/> to its matching closing brace (brace counting). Empty when not found.</summary>
    internal static string Braced(string text, string header)
    {
        var m = Regex.Match(text, header, RegexOptions.Multiline);
        if (!m.Success) return string.Empty;
        var start = text.LastIndexOf('\n', m.Index) + 1;
        var depth = 0;
        var opened = false;
        // counting starts at the header's own opening brace (a placeholder such as {$WW_API_UPSTREAM:api:5400} before it is not the block)
        var from = m.Value.LastIndexOf('{') is var b and >= 0 ? m.Index + b : m.Index;
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                depth++;
                opened = true;
            }
            else if (text[i] == '}')
            {
                depth--;
                if (opened && depth == 0) return text[start..(i + 1)];
            }
        }

        return text[start..];
    }

    // ============================================================================ B Caddyfile edge: Host to the upstream, deliberate gate order

    internal static List<string> EdgeBlockProblems(string caddy)
    {
        var block = Braced(caddy, @"^\(http-edge\)\s*\{");
        if (block.Length == 0) return ["Caddyfile: no (http-edge) block"];
        var problems = new List<string>();
        var api = Braced(block, @"^\s*handle\s+/api/\*\s*\{");
        if (api.Length == 0) return ["(http-edge): no handle /api/* block"];
        var proxy = Braced(api, @"^\s*reverse_proxy\b[^\n]*\{");
        if (!Regex.IsMatch(proxy, @"(?m)^\s*header_up\s+Host\s+\{upstream_hostport\}\s*$"))
        {
            problems.Add("(http-edge) /api/* reverse_proxy does not set header_up Host {upstream_hostport} (the load balancer's host name reaches the API)");
        }

        var apiAt = block.IndexOf(api, StringComparison.Ordinal);
        foreach (var gate in new[] { "@foreign", "@nokey" })
        {
            var h = Regex.Match(block, $@"(?m)^\s*handle\s+{Regex.Escape(gate)}\s*\{{");
            if (!h.Success || h.Index > apiAt) problems.Add($"(http-edge): the handle {gate} (403) does not stand before handle /api/*");
        }

        var comments = block.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('#')).ToList();
        if (!comments.Any(c => Regex.IsMatch(c, @"(?i)\b(deliberate(ly)?|on purpose|intentional(ly)?)\b") && Regex.IsMatch(c, @"(?i)\b(order|before|first)\b")))
        {
            problems.Add("(http-edge): no comment line says the gate order (the @foreign and @nokey 403 handles before /api/*) is deliberate");
        }

        return problems;
    }

    private const string PlantedCaddyBad = """
        (http-edge) {
        	import security-headers
        	@foreign expression `{env.WW_EDGE_FDID} != "" && {http.request.header.X-Azure-FDID} != {env.WW_EDGE_FDID}`
        	handle @foreign {
        		respond 403
        	}
        	@nokey expression `{env.WW_EDGE_KEY} != "" && {http.request.header.X-WW-Edge-Key} != {env.WW_EDGE_KEY}`
        	handle @nokey {
        		respond 403
        	}
        	handle /api/* {
        		reverse_proxy {$WW_API_UPSTREAM:api:5400} {
        			header_up X-Forwarded-Proto https
        			health_uri /healthz
        		}
        	}
        	handle {
        		file_server
        	}
        }

        http://:8080 {
        	import http-{$WW_TLS_MODE}
        }
        """;

    private const string PlantedCaddyGood = """
        (http-edge) {
        	import security-headers
        	# the gate order is deliberate: the @foreign and @nokey 403 handles come before /api/* and the web build
        	@foreign expression `{env.WW_EDGE_FDID} != "" && {http.request.header.X-Azure-FDID} != {env.WW_EDGE_FDID}`
        	handle @foreign {
        		respond 403
        	}
        	@nokey expression `{env.WW_EDGE_KEY} != "" && {http.request.header.X-WW-Edge-Key} != {env.WW_EDGE_KEY}`
        	handle @nokey {
        		respond 403
        	}
        	handle /api/* {
        		reverse_proxy {$WW_API_UPSTREAM:api:5400} {
        			header_up Host {upstream_hostport}
        			header_up X-Forwarded-Proto https
        			health_uri /healthz
        		}
        	}
        	handle {
        		file_server
        	}
        }
        """;

    [Fact] // B: (http-edge) /api/* reverse_proxy sets header_up Host {upstream_hostport}; the 403 gates stand before /api/*; a comment says the order is deliberate
    public void B_GivenCaddyfile_WhenEdgeBlockScanned_ThenHostToUpstreamAndGateOrderDocumented()
    {
        var p = EdgeBlockProblems(Read("deploy", "Caddyfile"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // B controls
    public void B_Control_GivenPlantedCaddyfiles_WhenScanned_ThenBadReportedGoodPassed()
    {
        var bad = EdgeBlockProblems(PlantedCaddyBad);
        Assert.Contains(bad, p => p.Contains("header_up Host", StringComparison.Ordinal));
        Assert.Contains(bad, p => p.Contains("deliberate", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(EdgeBlockProblems(PlantedCaddyGood)));
        // gate moved after /api/* is reported; a Host line in the OTHER (https) site does not count
        var moved = PlantedCaddyGood.Replace("\thandle @nokey {\n\t\trespond 403\n\t}\n", string.Empty, StringComparison.Ordinal)
            .Replace("\thandle {\n\t\tfile_server", "\thandle @nokey {\n\t\trespond 403\n\t}\n\thandle {\n\t\tfile_server", StringComparison.Ordinal);
        Assert.Contains(EdgeBlockProblems(moved), p => p.Contains("@nokey", StringComparison.Ordinal));
        Assert.Contains(EdgeBlockProblems(PlantedCaddyBad + "\nhttps://x:8443 {\n\thandle /api/* {\n\t\treverse_proxy api:5400 {\n\t\t\theader_up Host {upstream_hostport}\n\t\t}\n\t}\n}\n"),
            p => p.Contains("header_up Host", StringComparison.Ordinal));
    }

    // ============================================================================ D rerun order: images, migrate with the new tools image, services

    private static List<string> Code(string script, bool ps1) =>
        ps1 ? Run18Gate4KitTests.CodeLines(script) : Run18Gate4KitTests.CodeLines(Run18RoundR4KitTests.NoComments(script));

    /// <summary>Function definitions (sh `name() {`, ps1 `function Name`) with their first and last code line (brace counting).</summary>
    internal static Dictionary<string, (int Start, int End)> Functions(List<string> code, bool ps1)
    {
        var result = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        for (var i = 0; i < code.Count; i++)
        {
            var m = ps1 ? Regex.Match(code[i], @"^\s*function\s+([\w-]+)") : Regex.Match(code[i], @"^\s*([A-Za-z_][\w-]*)\s*\(\)\s*\{");
            if (!m.Success) continue;
            var depth = 0;
            var opened = false;
            var end = i;
            for (var j = i; j < code.Count; j++)
            {
                end = j;
                foreach (var ch in code[j])
                {
                    if (ch == '{')
                    {
                        depth++;
                        opened = true;
                    }
                    else if (ch == '}')
                    {
                        depth--;
                    }
                }

                if (opened && depth <= 0) break;
            }

            result[m.Groups[1].Value] = (i, end);
        }

        return result;
    }

    private static bool Calls(string line, string name) => Regex.IsMatch(line, $@"(?<![\w-]){Regex.Escape(name)}(?![\w-])");

    /// <summary>
    /// Code lines OUTSIDE function bodies where <paramref name="does"/> happens: the line itself does it, or it calls a function whose body does it
    /// (transitively). Ascending.
    /// </summary>
    internal static List<int> Where(List<string> code, Dictionary<string, (int Start, int End)> fns, Func<string, bool> does)
    {
        var hits = new HashSet<string>(StringComparer.Ordinal);
        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (name, (s, e)) in fns)
            {
                if (hits.Contains(name)) continue;
                var body = Enumerable.Range(s, e - s + 1).Select(i => code[i]).ToList();
                if (body.Any(does) || body.Any(l => hits.Any(h => h != name && Calls(l, h))))
                {
                    hits.Add(name);
                    changed = true;
                }
            }
        }

        var inside = new bool[code.Count];
        foreach (var (s, e) in fns.Values) for (var i = s; i <= e; i++) inside[i] = true;
        return [.. Enumerable.Range(0, code.Count).Where(i => !inside[i] && (does(code[i]) || hits.Any(h => Calls(code[i], h))))];
    }

    private static bool IsPush(string l) => Regex.IsMatch(l, @"\bdocker\b.*\bpush\b");

    private static readonly Regex ToolsTarget = new(@"aws_ecs_task_definition\.app\[[\\`]*[""']tools[\\`]*[""']\]");

    private static bool IsTarget(string l) => l.Contains("-target", StringComparison.Ordinal) && ToolsTarget.IsMatch(l);

    private static bool IsTfApply(string l) => Regex.IsMatch(l, @"(terraform|TF\[@\]|\$tf\b)") && Regex.IsMatch(l, @"\bapply\b");

    private static bool IsRunTask(string l) => Regex.IsMatch(l, @"\becs\b.*\brun-task\b|'run-task'");

    private static bool IsRerunGuard(string l) => Regex.IsMatch(l, @"^\s*(if|elif|\}\s*elseif|elseif)\b") && Regex.IsMatch(l, @"(?i)apps_?exist|rerun|upgrade|phase1apps|existing");

    internal static List<string> AwsRerunProblems(string script, string name, bool ps1)
    {
        var code = Code(script, ps1);
        var fns = Functions(code, ps1);
        var targetPlans = code.Where(IsTarget).SelectMany(l => Regex.Matches(l, @"[\w.-]+\.(?:tf)?plan\b").Select(m => m.Value)).ToHashSet(StringComparer.Ordinal);
        bool Rolls(string l) => IsTfApply(l) && !IsTarget(l) && !targetPlans.Any(p => l.Contains(p, StringComparison.Ordinal));

        var targets = Where(code, fns, IsTarget);
        if (targets.Count == 0) return [$"{name}: no terraform -target of aws_ecs_task_definition.app[\"tools\"] (a rerun rolls the services onto the new image before migrate)"];
        var t = targets[0];
        var problems = new List<string>();
        if (!Enumerable.Range(0, t).Any(g => IsRerunGuard(code[g]) && Indent(code[t]) > Indent(code[g])))
        {
            problems.Add($"{name}: the tools task definition -target is not inside an if on the existing-services check: {Cut(code[t])}");
        }

        if (!Where(code, fns, IsPush).Any(p => p < t)) problems.Add($"{name}: the images are not pushed before the tools task definition -target");
        var rolls = Where(code, fns, Rolls);
        var r = rolls.Where(i => i > t).DefaultIfEmpty(-1).First();
        if (r < 0) return [.. problems, $"{name}: no full terraform apply (rolling the services) after the tools task definition -target"];
        var tools = Where(code, fns, IsRunTask);
        if (!tools.Any(i => i > t && i < r)) problems.Add($"{name}: on a rerun the tools steps (ecs run-task) do not run between the tools -target and the services apply: {Cut(code[r])}");
        if (!tools.Any(i => i > rolls[^1])) problems.Add($"{name}: on a first install the tools steps no longer run after the services apply");
        return problems;
    }

    private static bool IsImageUpdate(string l) =>
        Regex.IsMatch(l, @"\bcontainerapp\b") && Regex.IsMatch(l, @"\bupdate\b") && l.Contains("--image", StringComparison.Ordinal) && Regex.IsMatch(l, @"\btools\b");

    private static bool IsJobStart(string l) => Regex.IsMatch(l, @"\bcontainerapp\b.*\bjob\b.*\bstart\b|'job',\s*'start'");

    private static bool IsJobRead(string l) => Regex.IsMatch(l, @"\bcontainerapp\s+job\s+(show|list)\b|'job',\s*'(show|list)'");

    private static bool IsPhase2(string l) => Regex.IsMatch(l, @"\bdeployment\b.*\bgroup\b.*\bcreate\b") && l.Contains("deployApps=true", StringComparison.Ordinal);

    internal static List<string> AzureRerunProblems(string script, string name, bool ps1)
    {
        var code = Code(script, ps1);
        var fns = Functions(code, ps1);
        var updates = Where(code, fns, IsImageUpdate);
        if (updates.Count == 0) return [$"{name}: no az containerapp job update --container-name tools --image (a rerun runs migrate with the OLD tools image after the apps rolled)"];
        var u = updates[0];
        var problems = new List<string>();
        var read = Where(code, fns, IsJobRead).Where(i => i < u).DefaultIfEmpty(-1).First();
        if (read < 0) problems.Add($"{name}: the existing tools job is not looked up (az containerapp job show|list) before the image update");
        else if (!Enumerable.Range(read, u - read).Any(g => Regex.IsMatch(code[g], @"^\s*(if|elif|elseif)\b|^\s*if\s*\(") && Indent(code[u]) > Indent(code[g])))
        {
            problems.Add($"{name}: the tools image update is not inside an if on the existing-job lookup: {Cut(code[u])}");
        }

        if (!Where(code, fns, IsPush).Any(p => p < u)) problems.Add($"{name}: the images are not pushed before the tools job image update");
        var phase2 = Where(code, fns, IsPhase2);
        var p2 = phase2.Where(i => i > u).DefaultIfEmpty(-1).First();
        if (p2 < 0) return [.. problems, $"{name}: no phase-2 deployment (deployApps=true) after the tools job image update"];
        var tools = Where(code, fns, IsJobStart);
        if (!tools.Any(i => i >= u && i < p2)) problems.Add($"{name}: on a rerun the tools steps (job start) do not run between the image update and the phase-2 deployment");
        if (!tools.Any(i => i > phase2[^1])) problems.Add($"{name}: on a first install the tools steps no longer run after the phase-2 deployment");
        return problems;
    }

    internal static List<string> UpgradeOrderDocProblems(string md, string name)
    {
        var s6 = Run18Gate4KitTests.Section(md, "6");
        if (s6.Length == 0) return [$"{name}: no section 6"];
        var problems = new List<string>();
        if (Regex.IsMatch(s6, @"(?i)\bthen run the tools (task|job) `?migrate")) problems.Add($"{name} section 6 still says to run the tools migrate AFTER the services (\"Then run the tools ... migrate\")");
        var ordered = s6.Split('\n').Any(l => Regex.IsMatch(l, @"(?i)\bimages?\b.*\bmigrat\w*.*\b(services|apps)\b") && Regex.IsMatch(l, @"(?i)\btools\b")
            && Regex.IsMatch(l, @"(?i)\b(before|then|first|after)\b"));
        if (!ordered) problems.Add($"{name} section 6 does not state the safe upgrade order on one line: images, then migrate with the new tools image, then the services/apps");
        return problems;
    }

    // ---------------------------------------------------------------- planted scripts (AWS)

    private const string PlantedAwsShBad = """
        STATE_JSON=$("${TF[@]}" show -json) || fail "terraform show"
        APPS_EXIST=$(printf '%s' "$STATE_JSON" | "$PY" -c "...aws_ecs_service...")
        "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var "enable_apps=$APPS_EXIST" "-out=$TMP/phase1.plan" || fail "terraform plan (phase 1)"
        "${TF[@]}" apply -input=false "$TMP/phase1.plan" || fail "terraform apply (phase 1)"
        for img in api worker web; do
          docker push "$(out ecr_repositories "$img"):$TAG" || fail "docker push $img"
        done
        "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var enable_apps=true "-out=$TMP/phase2.plan" || fail "terraform plan (phase 2)"
        "${TF[@]}" apply -input=false "$TMP/phase2.plan" || fail "terraform apply (phase 2)"
        for step in "bootstrap-managed --create-database" migrate bootstrap-verify; do
          TASK=$(aws ecs run-task --region "$REGION" --cluster "$CLUSTER" --task-definition "$TASKDEF" --query 'tasks[0].taskArn' --output text) || fail "tools $step did not start"
        done
        """;

    private const string PlantedAwsShGood = """
        run_tools_steps() {
          for step in "bootstrap-managed --create-database" migrate bootstrap-verify; do
            TASK=$(aws ecs run-task --region "$REGION" --cluster "$CLUSTER" --task-definition "$TASKDEF" --query 'tasks[0].taskArn' --output text) || fail "tools $step did not start"
          done
        }
        STATE_JSON=$("${TF[@]}" show -json) || fail "terraform show"
        APPS_EXIST=$(printf '%s' "$STATE_JSON" | "$PY" -c "...aws_ecs_service...")
        "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var "enable_apps=$APPS_EXIST" "-out=$TMP/phase1.plan" || fail "terraform plan (phase 1)"
        "${TF[@]}" apply -input=false "$TMP/phase1.plan" || fail "terraform apply (phase 1)"
        for img in api worker web; do
          docker push "$(out ecr_repositories "$img"):$TAG" || fail "docker push $img"
        done
        if [ "$APPS_EXIST" = "true" ]; then
          "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var enable_apps=true -target='aws_ecs_task_definition.app["tools"]' "-out=$TMP/tools.plan" || fail "terraform plan (tools)"
          "${TF[@]}" apply -input=false "$TMP/tools.plan" || fail "terraform apply (tools)"
          run_tools_steps
        fi
        "${TF[@]}" plan -input=false "-var-file=$VARS_ABS" -var enable_apps=true "-out=$TMP/phase2.plan" || fail "terraform plan (phase 2)"
        "${TF[@]}" apply -input=false "$TMP/phase2.plan" || fail "terraform apply (phase 2)"
        if [ "$APPS_EXIST" != "true" ]; then run_tools_steps; fi
        """;

    private const string PlantedAwsPs1Bad = """
        $appsExist = @($state.values.root_module.resources | Where-Object { $_.type -eq 'aws_ecs_service' }).Count -gt 0
        Invoke-Checked terraform ($tf + @('apply', '-input=false', "$tmp\phase1.plan"))
        foreach ($img in 'api', 'worker', 'web') { Invoke-Checked docker @('tag', "wrenchwell/${img}:$tag", "x:$tag"); Invoke-Checked docker @('push', "x:$tag") }
        Invoke-Checked terraform ($tf + @('apply', '-input=false', "$tmp\phase2.plan"))
        foreach ($step in @(@('migrate'))) {
            $task = & aws ecs run-task --region $region --cluster $c --task-definition $d --query 'tasks[0].taskArn' --output text
        }
        """;

    private const string PlantedAwsPs1Good = """
        function Invoke-ToolsSteps {
            foreach ($step in @(@('bootstrap-managed', '--create-database'), @('migrate'), @('bootstrap-verify'))) {
                $task = & aws ecs run-task --region $region --cluster $c --task-definition $d --query 'tasks[0].taskArn' --output text
                if ($LASTEXITCODE -ne 0) { throw "tools $($step[0]) did not start" }
            }
        }
        $appsExist = @($state.values.root_module.resources | Where-Object { $_.type -eq 'aws_ecs_service' }).Count -gt 0
        Invoke-Checked terraform ($tf + @('apply', '-input=false', "$tmp\phase1.plan"))
        foreach ($img in 'api', 'worker', 'web') { Invoke-Checked docker @('tag', "wrenchwell/${img}:$tag", "x:$tag"); Invoke-Checked docker @('push', "x:$tag") }
        if ($appsExist) {
            Invoke-Checked terraform ($tf + @('apply', '-input=false', '-auto-approve', "-var-file=$varPath", '-var', 'enable_apps=true', '-target=aws_ecs_task_definition.app["tools"]'))
            Invoke-ToolsSteps
        }
        Invoke-Checked terraform ($tf + @('apply', '-input=false', "$tmp\phase2.plan"))
        if (-not $appsExist) { Invoke-ToolsSteps }
        """;

    // ---------------------------------------------------------------- planted scripts (Azure)

    private const string PlantedAzShBad = """
        INFRA=$(az deployment group create "${P[@]}" --parameters deployApps=false --query properties.outputs -o json) || fail "phase 1 deployment"
        for img in api worker web; do
          docker push "$REGISTRY/wrenchwell/$img:$TAG" || fail "docker push $img"
        done
        APPS=$(az deployment group create "${P[@]}" --parameters deployApps=true --query properties.outputs -o json) || fail "phase 2 deployment"
        run_tools() {
          az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --args "$1" -o none || fail "tools $1 (update)"
          EXEC=$(az containerapp job start --name "$JOB" --resource-group "$RG" --query name -o tsv) || fail "tools $1"
        }
        run_tools migrate
        """;

    private const string PlantedAzShGood = """
        run_tools() {
          az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --args "$1" -o none || fail "tools $1 (update)"
          EXEC=$(az containerapp job start --name "$JOB" --resource-group "$RG" --query name -o tsv) || fail "tools $1"
        }
        run_all_tools() { run_tools "bootstrap-managed --create-database"; run_tools migrate; run_tools bootstrap-verify; }
        INFRA=$(az deployment group create "${P[@]}" --parameters deployApps=false --query properties.outputs -o json) || fail "phase 1 deployment"
        JOB=$(az containerapp job list --resource-group "$RG" --query "[?ends_with(name, '-tools')].name | [0]" -o tsv) || fail "job lookup"
        for img in api worker web; do
          docker push "$REGISTRY/wrenchwell/$img:$TAG" || fail "docker push $img"
        done
        if [ -n "$JOB" ]; then
          az containerapp job update --name "$JOB" --resource-group "$RG" --container-name tools --image "$REGISTRY/wrenchwell/api:$TAG" -o none || fail "tools image"
          run_all_tools
        fi
        APPS=$(az deployment group create "${P[@]}" --parameters deployApps=true --query properties.outputs -o json) || fail "phase 2 deployment"
        if [ -z "$EXISTING_JOB" ]; then JOB=$(out "$APPS" toolsJobName); run_all_tools; fi
        """;

    private const string PlantedAzPs1Bad = """
        $infra = & az deployment group create @params --parameters deployApps=false --query properties.outputs -o json | ConvertFrom-Json
        foreach ($img in 'api', 'worker', 'web') {
            & docker push "$registry/wrenchwell/${img}:$tag"; if ($LASTEXITCODE -ne 0) { throw "docker push $img failed" }
        }
        $apps = & az deployment group create @params --parameters deployApps=true --query properties.outputs -o json | ConvertFrom-Json
        foreach ($step in @('migrate')) {
            Az @('containerapp', 'job', 'update', '--name', $apps.toolsJobName.value, '--resource-group', $ResourceGroup, '--container-name', 'tools', '--args', $step, '-o', 'none')
            $exec = & az containerapp job start --name $apps.toolsJobName.value --resource-group $ResourceGroup --query name -o tsv
        }
        """;

    private const string PlantedAzPs1Good = """
        function Invoke-ToolsSteps([string]$job) {
            foreach ($step in @('bootstrap-managed --create-database', 'migrate', 'bootstrap-verify')) {
                Az @('containerapp', 'job', 'update', '--name', $job, '--resource-group', $ResourceGroup, '--container-name', 'tools', '--args', $step, '-o', 'none')
                $exec = & az containerapp job start --name $job --resource-group $ResourceGroup --query name -o tsv
            }
        }
        $infra = & az deployment group create @params --parameters deployApps=false --query properties.outputs -o json | ConvertFrom-Json
        $existingJob = & az containerapp job show --name "$prefix-tools" --resource-group $ResourceGroup --query name -o tsv 2>$null
        foreach ($img in 'api', 'worker', 'web') {
            & docker push "$registry/wrenchwell/${img}:$tag"; if ($LASTEXITCODE -ne 0) { throw "docker push $img failed" }
        }
        if ($existingJob) {
            Az @('containerapp', 'job', 'update', '--name', $existingJob, '--resource-group', $ResourceGroup, '--container-name', 'tools', '--image', "$registry/wrenchwell/api:$tag", '-o', 'none')
            Invoke-ToolsSteps $existingJob
        }
        $apps = & az deployment group create @params --parameters deployApps=true --query properties.outputs -o json | ConvertFrom-Json
        if (-not $existingJob) { Invoke-ToolsSteps $apps.toolsJobName.value }
        """;

    [Fact] // D: deploy/aws install.sh / install.ps1 on a rerun: push, then -target the tools task definition, then the tools steps, then the full apply; first install unchanged
    public void D_GivenAwsInstallScripts_WhenScanned_ThenRerunMigratesBeforeServicesRoll()
    {
        var p = AwsRerunProblems(Read("deploy", "aws", "install.sh"), "aws/install.sh", ps1: false)
            .Concat(AwsRerunProblems(Read("deploy", "aws", "install.ps1"), "aws/install.ps1", ps1: true)).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // D: deploy/azure install.sh / install.ps1 on a rerun: push, then job update --image (tools), then the tools steps, then phase 2; first install unchanged
    public void D_GivenAzureInstallScripts_WhenScanned_ThenRerunMigratesBeforeAppsRoll()
    {
        var p = AzureRerunProblems(Read("deploy", "azure", "install.sh"), "azure/install.sh", ps1: false)
            .Concat(AzureRerunProblems(Read("deploy", "azure", "install.ps1"), "azure/install.ps1", ps1: true)).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // D: docs/install/aws.md and azure.md section 6 state the safe order: images, then migrate with the new tools image, then the services
    public void D_GivenInstallGuides_WhenSection6Scanned_ThenSafeUpgradeOrderStated()
    {
        var p = UpgradeOrderDocProblems(Read("docs", "install", "aws.md"), "aws.md")
            .Concat(UpgradeOrderDocProblems(Read("docs", "install", "azure.md"), "azure.md")).ToList();
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // D controls (AWS)
    public void D_Control_GivenPlantedAwsScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Contains(AwsRerunProblems(PlantedAwsShBad, "bad sh", ps1: false), p => p.Contains("-target", StringComparison.Ordinal));
        Assert.Contains(AwsRerunProblems(PlantedAwsPs1Bad, "bad ps1", ps1: true), p => p.Contains("-target", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(AwsRerunProblems(PlantedAwsShGood, "good sh", ps1: false)));
        Assert.Equal("(none)", Problems(AwsRerunProblems(PlantedAwsPs1Good, "good ps1", ps1: true)));
        // the tools steps moved after the full apply on the rerun branch are reported
        var late = PlantedAwsShGood.Replace("  run_tools_steps\nfi\n", "fi\n", StringComparison.Ordinal);
        Assert.Contains(AwsRerunProblems(late, "late sh", ps1: false), p => p.Contains("between the tools -target", StringComparison.Ordinal));
        // the push moved after the -target is reported
        var push = "for img in api worker web; do\n  docker push \"$(out ecr_repositories \"$img\"):$TAG\" || fail \"docker push $img\"\ndone\n";
        var pushLate = PlantedAwsShGood.Replace(push, string.Empty, StringComparison.Ordinal).Replace("  run_tools_steps\nfi\n", "  run_tools_steps\nfi\n" + push, StringComparison.Ordinal);
        Assert.Contains(AwsRerunProblems(pushLate, "push late sh", ps1: false), p => p.Contains("not pushed before", StringComparison.Ordinal));
        // a -target outside any rerun if is reported; the first-install tools run removed is reported
        Assert.Contains(AwsRerunProblems(PlantedAwsShGood.Replace("if [ \"$APPS_EXIST\" = \"true\" ]; then\n", "{\n", StringComparison.Ordinal).Replace("  run_tools_steps\nfi\n", "  run_tools_steps\n}\n", StringComparison.Ordinal), "unguarded", ps1: false),
            p => p.Contains("not inside an if", StringComparison.Ordinal));
        Assert.Contains(AwsRerunProblems(PlantedAwsPs1Good.Replace("if (-not $appsExist) { Invoke-ToolsSteps }", string.Empty, StringComparison.Ordinal), "no first", ps1: true),
            p => p.Contains("first install", StringComparison.Ordinal));
    }

    [Fact] // D controls (Azure)
    public void D_Control_GivenPlantedAzureScripts_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Contains(AzureRerunProblems(PlantedAzShBad, "bad sh", ps1: false), p => p.Contains("--image", StringComparison.Ordinal));
        Assert.Contains(AzureRerunProblems(PlantedAzPs1Bad, "bad ps1", ps1: true), p => p.Contains("--image", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(AzureRerunProblems(PlantedAzShGood, "good sh", ps1: false)));
        Assert.Equal("(none)", Problems(AzureRerunProblems(PlantedAzPs1Good, "good ps1", ps1: true)));
        var late = PlantedAzPs1Good.Replace("    Invoke-ToolsSteps $existingJob\n}\n", "}\n", StringComparison.Ordinal);
        Assert.Contains(AzureRerunProblems(late, "late ps1", ps1: true), p => p.Contains("between the image update", StringComparison.Ordinal));
        var noLookup = PlantedAzShGood.Replace("JOB=$(az containerapp job list --resource-group \"$RG\" --query \"[?ends_with(name, '-tools')].name | [0]\" -o tsv) || fail \"job lookup\"\n", string.Empty, StringComparison.Ordinal);
        Assert.Contains(AzureRerunProblems(noLookup, "no lookup", ps1: false), p => p.Contains("not looked up", StringComparison.Ordinal));
    }

    private const string PlantedDocBad = """
        ## 6. Upgrade and rollback
        - **Upgrade:** set the new `image_tag`, run the install script again with the new release tarball. The new images are pushed, phase 2 shows the task definition change. Then run the tools task `migrate` and `bootstrap-verify`. Migrations are additive.
        - **Rollback:** set `image_tag` back.

        ## 7. Next
        """;

    private const string PlantedDocGood = """
        ## 6. Upgrade and rollback
        - **Upgrade:** set the new `image_tag` and run the install script again with the new release tarball. On a rerun the script keeps the safe order: the new images are pushed first, then the tools task with the new image runs `migrate` and `bootstrap-verify`, and only then the services roll to the new image.
        - **Rollback:** set `image_tag` back.

        ## 7. Next
        """;

    [Fact] // D controls (docs)
    public void D_Control_GivenPlantedGuides_WhenScanned_ThenBadReportedGoodPassed()
    {
        var bad = UpgradeOrderDocProblems(PlantedDocBad, "bad");
        Assert.Contains(bad, p => p.Contains("AFTER the services", StringComparison.Ordinal));
        Assert.Contains(bad, p => p.Contains("safe upgrade order", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(UpgradeOrderDocProblems(PlantedDocGood, "good")));
        // the order sentence outside section 6 does not count
        Assert.NotEmpty(UpgradeOrderDocProblems(PlantedDocBad + "\n" + PlantedDocGood.Replace("## 6.", "## 8.", StringComparison.Ordinal), "elsewhere"));
    }

    // ============================================================================ F restore: a database failure is not "(no file row)"

    internal static List<string> RowLookupProblems(string maintenance)
    {
        var region = Run18Gate4KitTests.Member(maintenance, @"public static async Task<\(int Written, int Skipped\)> RestoreFilesAsync\(");
        if (region.Length == 0) return ["StorageMaintenance.RestoreFilesAsync not found"];
        region = Regex.Replace(Regex.Replace(region, @"(?m)^\s*//.*$", string.Empty), @"(?m)\s//\s.*$", string.Empty);
        var problems = new List<string>();
        foreach (Match c in Regex.Matches(region, @"\bcatch\b[^{]*"))
        {
            var body = Braced(region[c.Index..], @"\bcatch\b");
            if (Regex.IsMatch(body, @"\(\s*sha\s*,[^)]*\)\s*=\s*\(\s*null\b|\bsha\s*=\s*null\b"))
            {
                problems.Add("a catch in RestoreFilesAsync sets sha to null, so a database failure is reported as \"(no file row)\": " + Cut(body.Split('\n').FirstOrDefault(l => l.Contains("null", StringComparison.Ordinal)) ?? body));
            }
        }

        if (!Regex.Matches(region, @"refused\.Add\(([^;]*)\);").Any(m => Regex.IsMatch(m.Groups[1].Value, @"(?i)database|could not be checked|not be checked|lookup")))
        {
            problems.Add("RestoreFilesAsync has no refusal of its own for a row lookup that failed (for example \"could not be checked against the database\")");
        }

        return problems;
    }

    private const string PlantedFBad = """
        public static class StorageMaintenance
        {
            public static async Task<(int Written, int Skipped)> RestoreFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default)
            {
                string? sha;
                bool cleared;
                try
                {
                    var row = await uow.RunAsync(org, s => Lookup(s, key), ct);
                    (sha, cleared) = (row?.Sha256, row?.ContentClearedAt is not null);
                }
                catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException or Npgsql.NpgsqlException)
                {
                    (sha, cleared) = (null, false);
                }

                if (sha is null)
                {
                    refused.Add($"{key} (no file row)");
                    continue;
                }
            }
        }
        """;

    private const string PlantedFGood = """
        public static class StorageMaintenance
        {
            public static async Task<(int Written, int Skipped)> RestoreFilesAsync(IServiceProvider sp, string tarPath, CancellationToken ct = default)
            {
                string? sha;
                bool cleared;
                try
                {
                    var row = await uow.RunAsync(org, s => Lookup(s, key), ct);
                    (sha, cleared) = (row?.Sha256, row?.ContentClearedAt is not null);
                }
                catch (Exception ex) when (ex is InvalidOperationException or DbUpdateException or Npgsql.NpgsqlException)
                {
                    refused.Add($"{key} (could not be checked against the database)");
                    continue;
                }

                if (sha is null)
                {
                    refused.Add($"{key} (no file row)");
                    continue;
                }
            }
        }
        """;

    [Fact] // F: RestoreFilesAsync never turns a failed row lookup into "(no file row)"; it has its own refusal text
    public void F_GivenStorageMaintenance_WhenRestoreScanned_ThenDatabaseFailureHasItsOwnRefusal()
    {
        var p = RowLookupProblems(Read("backend", "src", "Wrenchwell.Hosting", "StorageMaintenance.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // F controls
    public void F_Control_GivenPlantedRestore_WhenScanned_ThenBadReportedGoodPassed()
    {
        var bad = RowLookupProblems(PlantedFBad);
        Assert.Contains(bad, p => p.Contains("sets sha to null", StringComparison.Ordinal));
        Assert.Contains(bad, p => p.Contains("no refusal of its own", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(RowLookupProblems(PlantedFGood)));
        Assert.NotEmpty(RowLookupProblems(PlantedFGood.Replace("refused.Add($\"{key} (could not be checked against the database)\");", "sha = null;", StringComparison.Ordinal)));
    }

    // ============================================================================ G one summary above EnforceRateAsync

    internal static List<string> SummaryProblems(string src)
    {
        var lines = src.Split('\n');
        var at = Array.FindIndex(lines, l => Regex.IsMatch(l, @"\bTask\s+EnforceRateAsync\s*\("));
        if (at < 0) return ["MobileQuarantineService.EnforceRateAsync not found"];
        var count = 0;
        for (var j = at - 1; j >= 0; j--)
        {
            var t = lines[j].TrimStart();
            if (!(t.StartsWith("///", StringComparison.Ordinal) || t.StartsWith('['))) break;
            if (t.Contains("<summary>", StringComparison.Ordinal)) count++;
        }

        return count == 1 ? [] : [$"EnforceRateAsync carries {count} /// <summary> blocks directly above it (exactly one; the stale Run 18 R1 one goes)"];
    }

    private const string PlantedGBad = """
            /// <summary>
            /// Per-device envelope limit (K8-13). Run 18 R1: counted from the held rows.
            /// </summary>
            /// <summary>
            /// Run 18 Gate 4 review fix O3: every received envelope counts.
            /// </summary>
            private async Task EnforceRateAsync(Guid orgId, Guid deviceId, Guid by, int envelopes, int perMinute, CancellationToken ct)
        """;

    private const string PlantedGGood = """
            /// <summary>
            /// Run 18 Gate 4 review fix O3: every received envelope counts.
            /// </summary>
            private async Task EnforceRateAsync(Guid orgId, Guid deviceId, Guid by, int envelopes, int perMinute, CancellationToken ct)
        """;

    [Fact] // G: exactly one /// <summary> block directly above MobileQuarantineService.EnforceRateAsync
    public void G_GivenMobileQuarantineService_WhenScanned_ThenOneSummaryAboveEnforceRate()
    {
        var p = SummaryProblems(Read("backend", "src", "Wrenchwell.Modules.Mobile", "MobileQuarantineService.cs"));
        Assert.True(p.Count == 0, Problems(p));
    }

    [Fact] // G controls
    public void G_Control_GivenPlantedDocComments_WhenScanned_ThenBadReportedGoodPassed()
    {
        Assert.Contains(SummaryProblems(PlantedGBad), p => p.Contains("2 ///", StringComparison.Ordinal));
        Assert.Equal("(none)", Problems(SummaryProblems(PlantedGGood)));
        Assert.Contains(SummaryProblems("    private async Task EnforceRateAsync(Guid orgId)\n"), p => p.Contains("0 ///", StringComparison.Ordinal));
    }
}
