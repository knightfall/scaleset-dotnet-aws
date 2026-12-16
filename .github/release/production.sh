#!/usr/bin/env bash
set -euo pipefail

fail() {
  printf '%s\n' "$1" >&2
  exit 1
}

case "$#:${1:-}" in
  0:|1:--settings-only) ;;
  *) fail 'Use production.sh with no arguments or --settings-only.' ;;
esac

repo="repos/$GITHUB_REPOSITORY"
owner_review=false
if [[ "$GITHUB_REPOSITORY" == knightfall/scaleset-dotnet-aws && "${RELEASE_TAG:-}" == v0.1.0-rc.1 ]]; then
  owner_review=true
fi
[[ -n "${RELEASE_SETTINGS_READ_TOKEN:-}" ]] || fail 'Configure RELEASE_SETTINGS_READ_TOKEN in production.'
settings_token=$RELEASE_SETTINGS_READ_TOKEN
unset RELEASE_SETTINGS_READ_TOKEN

settings_read() {
  GH_TOKEN="$settings_token" gh api "$@" 2>/dev/null
}

settings_read "$repo/immutable-releases" | jq -e '.enabled == true' > /dev/null ||
  fail 'Enable immutable releases and verify that RELEASE_SETTINGS_READ_TOKEN can read repository administration settings.'
settings_read "$repo" | jq -e --argjson owner_review "$owner_review" '
  .default_branch == "main" and
  ($owner_review == false or (.id == 1468705707 and .owner.type == "User" and .owner.id == 1456008))
' > /dev/null || fail 'Check the repository default branch and approved release owner.'

ruleset_ids=$(settings_read --paginate --slurp "$repo/rulesets?includes_parents=true&targets=branch,tag&per_page=100" |
  jq -er --arg repo "$GITHUB_REPOSITORY" '
    [.[][] | select(.enforcement == "active" and .source_type == "Repository" and .source == $repo) | .id] |
    select(length > 0 and all(.[]; type == "number" and . > 0 and . == floor)) | unique[]
  ') || fail 'Could not discover active repository branch and tag rulesets.'
rulesets=$(mktemp)
trap 'rm -f "$rulesets"' EXIT
while IFS= read -r id; do
  settings_read "$repo/rulesets/$id" >> "$rulesets" || fail 'Could not read an active repository ruleset.'
done <<< "$ruleset_ids"
unset settings_token
jq -se --arg repo "$GITHUB_REPOSITORY" --argjson owner_review "$owner_review" \
  -f .github/release/production-rules.jq "$rulesets" > /dev/null 2>&1 ||
  fail 'Required main and release-tag rulesets or explicit bypass evidence are missing. Check rule targeting, enforcement and settings token visibility.'

if [[ "${1:-}" == --settings-only ]]; then
  printf '%s\n' 'Read-only repository release settings verified.'
  exit 0
fi

gh api "$repo/environments/production" | jq -e --argjson owner_review "$owner_review" '
  .can_admins_bypass == false and .deployment_branch_policy.custom_branch_policies == true
  and ([.protection_rules[] | select(.type == "required_reviewers")] |
    length == 1 and (.[0] |
      if $owner_review then
        .prevent_self_review == false and (.reviewers | length == 1)
        and .reviewers[0].type == "User" and .reviewers[0].reviewer.id == 1456008
      else
        .prevent_self_review == true and (.reviewers | type == "array" and length > 0)
      end))
' > /dev/null || fail 'Production must have required reviewers matching the release policy, no administrator bypass and a custom deployment branch policy.'
gh api "$repo/environments/production/deployment-branch-policies" | jq -e '
  .total_count == 1 and .branch_policies[0].name == "main" and .branch_policies[0].type == "branch"
' > /dev/null || fail 'Production must permit only the main branch.'
