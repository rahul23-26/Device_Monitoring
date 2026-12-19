// CI and CD of EdgeAI on Jenkins: free, on any machine with Docker (infrastructure/jenkins starts a Jenkins that
// already knows this job). The stages are those of .github/workflows/ci.yml for one machine; each one runs the script
// of the same name in infrastructure/jenkins/stages, in a container of the tool it needs.
// Not here: the second processor type and the Kubernetes installation, which need machines of their own.
pipeline {
    agent any
    options {
        timestamps()
        disableConcurrentBuilds()
        timeout(time: 150, unit: 'MINUTES')
        buildDiscarder(logRotator(numToKeepStr: '20'))
    }
    triggers {
        pollSCM('H/5 * * * *') // looks for new commits every five minutes; no address of Jenkins has to be reachable from outside
    }
    parameters {
        booleanParam(name: 'PLATFORM', defaultValue: true, description: 'Install the complete platform and run the five-step demonstration, backup, restore and scans (about 25 minutes)')
        booleanParam(name: 'DEPLOY', defaultValue: false, description: 'After every stage passed: install this version (see DEPLOY_TARGET)')
        choice(name: 'DEPLOY_TARGET', choices: ['server', 'portal'], description: 'server: the full installation of setup.sh in EDGEAI_DEPLOY_DIR (devices on 7443, MQTT, agent packages for Add Device), updated with update.sh after a backup. portal: docker-compose.prod.yml, one port, no real devices')
        string(name: 'DEPLOY_PORT', defaultValue: '8080', description: 'Port the deployed console is published on')
        string(name: 'CONSOLE_BRANCH', defaultValue: 'devlopment-frontend', description: 'Branch that holds the console when the checked-out branch has no frontend folder')
    }
    environment {
        STAGES = 'infrastructure/jenkins/stages'
    }
    stages {
        stage('Sources') {
            steps {
                // The backend branch has no console: it is taken from its own branch, fresh for every build.
                sh '''
                    if [ -z "$(git ls-tree -d HEAD frontend/edge-ai-dashboard)" ]; then
                      rm -rf frontend
                      git fetch --depth 1 origin "$CONSOLE_BRANCH" && git checkout FETCH_HEAD -- frontend
                      echo "Console: $(git log -1 --format='%h %s' FETCH_HEAD)"
                    fi
                    echo "Platform: $(git log -1 --format='%h %s')"
                    docker version --format 'Docker engine {{.Server.Version}} ({{.Server.Arch}})'
                '''
            }
        }
        stage('Backend') {
            steps {
                sh '''
                    docker rm -f edgeai-ci-postgres > /dev/null 2>&1 || true
                    docker run -d --name edgeai-ci-postgres --network host -e POSTGRES_HOST_AUTH_METHOD=trust postgres:18 > /dev/null
                    for i in $(seq 30); do docker exec edgeai-ci-postgres pg_isready -q -U postgres && break; sleep 2; done
                    $STAGES/in-image.sh mcr.microsoft.com/dotnet/sdk:10.0 $STAGES/backend.sh \
                      -e EDGEAI_TEST_DB="Host=localhost;Username=postgres;Database=postgres" -v edgeai-ci-nuget:/root/.nuget/packages
                '''
            }
            post {
                always { sh 'docker rm -f edgeai-ci-postgres > /dev/null 2>&1 || true' }
            }
        }
        stage('Agent') {
            steps {
                // A native build for the processor of this machine, then a start without .NET installed.
                sh '''
                    case "$(docker version --format '{{.Server.Arch}}')" in arm64|aarch64) rid=linux-arm64 ;; *) rid=linux-x64 ;; esac
                    docker build -q -f infrastructure/docker/edge-agent.Dockerfile --build-arg RID=$rid -t edgeai/agent .
                    docker rm -f edgeai-ci-agent > /dev/null 2>&1 || true
                    docker run -d --name edgeai-ci-agent -e EDGEAGENT_Agent__DeviceCode=ci -e EDGEAGENT_Agent__ApiBaseUrl=https://127.0.0.1:1 edgeai/agent > /dev/null
                    sleep 5; docker logs edgeai-ci-agent 2>&1 | head -8
                    docker logs edgeai-ci-agent 2>&1 | grep -q "EdgeAI"
                '''
            }
            post {
                always { sh 'docker rm -f edgeai-ci-agent > /dev/null 2>&1 || true' }
            }
        }
        stage('AI services') {
            steps {
                sh '$STAGES/in-image.sh python:3.13 $STAGES/python.sh -v edgeai-ci-pip:/root/.cache/pip'
            }
        }
        stage('Console') {
            steps {
                sh '$STAGES/in-image.sh node:24 $STAGES/console.sh -v edgeai-ci-npm:/root/.npm'
            }
        }
        stage('Platform') {
            when { expression { params.PLATFORM } }
            steps {
                sh 'bash $STAGES/platform.sh'
            }
            post {
                always {
                    sh 'cd infrastructure/docker && docker compose --profile demo --profile monitoring down -v > /dev/null 2>&1 || true'
                }
            }
        }
        stage('Deploy') {
            when { expression { params.DEPLOY } }
            steps {
                sh 'bash $STAGES/deploy.sh'
            }
        }
    }
    post {
        always {
            archiveArtifacts artifacts: 'artifacts/jenkins/*.log', allowEmptyArchive: true
        }
    }
}
