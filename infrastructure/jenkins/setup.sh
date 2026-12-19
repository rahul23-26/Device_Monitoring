#!/usr/bin/env bash
# Prepares Jenkins once: a random password for the user "admin" and an empty place for the repository token.
# Existing files are kept, so it can be repeated.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p secrets && chmod 700 secrets
[ -s secrets/jenkins-admin-password ] || printf 'Jenkins-%s' "$(openssl rand -hex 10)" > secrets/jenkins-admin-password
# Empty for a public repository. For a private one: a token that may read the repository, and in .env
# EDGEAI_REPO_URL, EDGEAI_REPO_USER and EDGEAI_REPO_CREDENTIALS=repository.
[ -f secrets/repository-token ] || : > secrets/repository-token
[ -f .env ] || printf '# Settings of this Jenkins. Secrets are in secrets/.\n' > .env
echo "Ready. Start:   docker compose up -d --build"
echo "Jenkins:        http://localhost:${JENKINS_PORT:-8090}/   user: admin   password: in $(pwd)/secrets/jenkins-admin-password"
