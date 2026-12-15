.PHONY: check check-dotnet check-cdk check-lifecycle check-integration check-imported-table check-hello-admission restore-cdk

MINISTACK_PYTHON ?= python3
MINISTACK_TEST_OPTIONS ?=
LIFECYCLE_TESTS = tests/Knightfall.ScaleSet.Aws.Lifecycle.Tests/Knightfall.ScaleSet.Aws.Lifecycle.Tests.csproj
INTEGRATION_TESTS = tests/Knightfall.ScaleSet.Aws.IntegrationTests/Knightfall.ScaleSet.Aws.IntegrationTests.csproj

check: check-dotnet check-cdk
	$(MAKE) check-lifecycle
	$(MAKE) check-integration

check-dotnet:
	dotnet restore Knightfall.ScaleSet.Aws.slnx --locked-mode
	dotnet build Knightfall.ScaleSet.Aws.slnx --configuration Release --no-restore
	dotnet test --solution Knightfall.ScaleSet.Aws.slnx --configuration Release --no-build

restore-cdk:
	test "$$(node --version)" = "v$$(cat .node-version)"
	test "$$(npm --version)" = "$$(node -p "require('./cdk/package.json').devEngines.packageManager.version")"
	npm --prefix cdk ci --engine-strict --ignore-scripts

check-cdk: restore-cdk
	npm --prefix cdk run lint
	npm --prefix cdk run format:check
	npm --prefix cdk run typecheck
	npm --prefix cdk test
	npm --prefix cdk run synth

check-lifecycle:
	dotnet restore $(LIFECYCLE_TESTS) --locked-mode
	dotnet build $(LIFECYCLE_TESTS) --configuration Release --no-restore
	$(MINISTACK_PYTHON) tests/ministack/run.py dotnet test --project $(LIFECYCLE_TESTS) --configuration Release --no-build $(MINISTACK_TEST_OPTIONS)

check-imported-table:
	$(MINISTACK_PYTHON) tests/ministack/run.py node --test cdk/test/imported-table.integration.ts

check-hello-admission:
	$(MINISTACK_PYTHON) tests/ministack/run.py node --test cdk/test/fargate-hello.integration.ts

check-integration: check-imported-table check-hello-admission
	dotnet restore $(INTEGRATION_TESTS) --locked-mode
	dotnet build $(INTEGRATION_TESTS) --configuration Release --no-restore
	$(MINISTACK_PYTHON) tests/ministack/run.py --with-iam dotnet test --project $(INTEGRATION_TESTS) --configuration Release --no-build $(MINISTACK_TEST_OPTIONS)
