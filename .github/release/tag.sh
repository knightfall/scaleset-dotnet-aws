# Shared by release preflight and publication.
require_unused_release_tag() {
  local tag=$1 expected=$2 refs
  local version='v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?'
  if [[ ! "$tag" =~ ^$version$ ]]; then
    echo 'Expected vMAJOR.MINOR.PATCH with an optional prerelease suffix.' >&2
    return 1
  fi

  refs=$(git ls-remote --exit-code --refs origin refs/heads/main "refs/tags/$tag") || return
  if [[ "$refs" != "$expected"$'\t'refs/heads/main ]]; then
    echo 'Release requires the current main head and an unused tag.' >&2
    return 1
  fi
}
