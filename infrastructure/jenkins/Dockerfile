# Jenkins for this repository: the Docker client, the plugins of a pipeline job and the job itself (casc.yaml).
# Started by compose.yml in this folder, see README.md.
FROM jenkins/jenkins:lts-jdk21
USER root
# docker and docker compose talk to the Docker engine next to Jenkins (service "docker" of compose.yml).
# sudo: the restore drill of the pipeline reads backups that only root may read, as on a server.
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates curl openssl sudo \
 && install -m 0755 -d /etc/apt/keyrings \
 && curl -fsSL https://download.docker.com/linux/debian/gpg -o /etc/apt/keyrings/docker.asc \
 && echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/debian $(. /etc/os-release && echo "$VERSION_CODENAME") stable" > /etc/apt/sources.list.d/docker.list \
 && apt-get update && apt-get install -y --no-install-recommends docker-ce-cli docker-compose-plugin docker-buildx-plugin \
 && rm -rf /var/lib/apt/lists/* \
 && echo "jenkins ALL=(ALL) NOPASSWD:ALL" > /etc/sudoers.d/jenkins
USER jenkins
COPY plugins.txt /usr/share/jenkins/plugins.txt
RUN jenkins-plugin-cli --plugin-file /usr/share/jenkins/plugins.txt
COPY casc.yaml /usr/share/jenkins/casc.yaml
ENV JAVA_OPTS="-Djenkins.install.runSetupWizard=false" CASC_JENKINS_CONFIG=/usr/share/jenkins/casc.yaml
HEALTHCHECK --interval=15s --timeout=5s --start-period=120s --retries=8 CMD ["curl", "-fsS", "-o", "/dev/null", "http://127.0.0.1:8080/login"]
