#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"

project=src/SampleLib
spacing=tooling/src/Ascom.Spacing
executable=samplib
case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*) executable=samplib.exe ;;
esac

die() {
  printf '%s\n' "$*" >&2
  exit 1
}

require_sdk() {
  local sdk
  sdk=$(dotnet --version) && [[ "$sdk" == 11.* ]] ||
    die "Install the .NET 11 SDK specified in global.json and ensure dotnet is on PATH."
}

publish() {
  dotnet publish "$project" -c Release --use-current-runtime --self-contained \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:DebugType=embedded -o ./publish
}

deployment_dir() {
  local directory=${SAMPLELIB_DEPLOY_DIR:-}
  if [[ -z "$directory" && -f .env ]]; then
    directory=$(sed -nE 's/^[[:space:]]*SAMPLELIB_DEPLOY_DIR[[:space:]]*=[[:space:]]*(.*)/\1/p' .env |
      tail -n 1 | sed -E 's/[[:space:]]+$//')
    case "$directory" in
      \"*\") directory=${directory:1:${#directory}-2} ;;
      \'*\') directory=${directory:1:${#directory}-2} ;;
    esac
  fi
  [[ -n "$directory" ]] || die 'Set SAMPLELIB_DEPLOY_DIR in your environment or .env.'
  case "$directory" in
    '~/'*) directory="$HOME/${directory:2}" ;;
    -*) directory="./$directory" ;;
  esac
  printf '%s\n' "$directory"
}

show_help() {
  local description
  case "${1:-}" in
    "") cat <<'HELP'
Usage: ./dev.sh COMMAND [ARGUMENTS]

  setup          Restore local development dependencies
  build          Build SampleLib in Release mode
  test           Build and run the Python smoke tests
  format         Run Ascom Spacing and CSharpier
  spacing        Alias for format
  run            Run SampleLib with the supplied arguments
  publish        Create a self-contained executable in ./publish
  deploy         Publish and install to SAMPLELIB_DEPLOY_DIR
  help           Show the command list or help for a command

Run ./dev.sh COMMAND --help for details.
HELP
      return ;;
    setup) description='Restore NuGet dependencies and CSharpier. Requires the .NET 11 SDK.' ;;
    build) description='Build SampleLib in Release mode.' ;;
    test) description='Build SampleLib in Release mode and run tests/smoke.py with Python 3.' ;;
    format|spacing) description='Format SampleLib source with Ascom Spacing, then CSharpier.' ;;
    run)
      printf 'Usage: ./dev.sh run [SAMPLELIB_ARGUMENTS]\nRun ./dev.sh run help or ./dev.sh run COMMAND [VERB] --help for SampleLib help.\n'
      return ;;
    publish) description='Publish a self-contained executable for this OS and architecture to ./publish.' ;;
    deploy) description='Publish and copy the executable to SAMPLELIB_DEPLOY_DIR, from the environment or .env.' ;;
    help) description='Show the command list or help for COMMAND. Usage: ./dev.sh help [COMMAND]' ;;
    *) die "Unknown command: $1" ;;
  esac
  printf 'Usage: ./dev.sh %s\n%s\n' "$1" "$description"
}

command=${1:-help}
case "$command" in
  -h|--help) show_help; exit 0 ;;
  help)
    [[ $# -le 2 ]] || die 'Usage: ./dev.sh help [COMMAND]'
    case "${2:-}" in
      -h|--help) show_help help ;;
      *) show_help "${2:-}" ;;
    esac
    exit 0 ;;
  setup|build|test|format|spacing|run|publish|deploy) shift ;;
  *) die "Unknown command: $command" ;;
esac
if [[ $# -eq 1 && ($1 == --help || $1 == -h) ]]; then
  show_help "$command"
  exit 0
fi
[[ "$command" == run || $# -eq 0 ]] || die "$command takes no arguments."

require_sdk
case "$command" in
  setup)
    command -v python3 >/dev/null ||
      printf 'Warning: Install Python 3 to run the smoke tests.\n' >&2
    dotnet tool restore
    dotnet restore "$project"
    dotnet restore "$spacing"
    dotnet tool run csharpier -- --version
    ;;
  build) dotnet build "$project" -c Release ;;
  test)
    command -v python3 >/dev/null || die 'Install Python 3 to run the smoke tests.'
    dotnet build "$project" -c Release
    python3 tests/smoke.py dotnet "$project/bin/Release/net11.0/samplib.dll"
    ;;
  format|spacing)
    dotnet tool restore
    dotnet run --project "$spacing" -- "$project"
    dotnet tool run csharpier -- format "$project"
    ;;
  run) dotnet run --project "$project" -c Release -- "$@" ;;
  publish) publish ;;
  deploy)
    destination=$(deployment_dir)
    publish
    mkdir -p -- "$destination"
    [[ ! -d "$destination/$executable" ]] || die "Deployment target is a directory: $destination/$executable"
    staged=$(mktemp "$destination/.samplib-deploy.XXXXXX")
    trap 'rm -f -- "$staged"' EXIT
    cp -p -- "publish/$executable" "$staged"
    mv -f -- "$staged" "$destination/$executable"
    printf 'Deployed %s\n' "$destination/$executable"
    ;;
esac
