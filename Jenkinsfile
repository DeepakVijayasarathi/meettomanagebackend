pipeline {
    agent any

    options {
        // Two deployments must never compete for the production container name/port.
        disableConcurrentBuilds(abortPrevious: true)
        timestamps()
        timeout(time: 30, unit: 'MINUTES')
    }

    environment {
        IMAGE_NAME         = 'deepakrajv/meettomanagebackend'
        CONTAINER_NAME     = 'meettomanagebackend'
        GITHUB_REPO        = 'https://github.com/DeepakVijayasarathi/meettomanagebackend.git'

        // Non-secret settings only. Every password/key comes from Jenkins credentials
        // (see "Jenkins setup required" at the bottom) -- never commit secret values here.
        DB_HOST            = 'postgres'
        DB_PORT            = '5432'
        // Shared master registry database -- create it once on the server (empty); the API
        // migrates it on startup. Client databases are created by the API at provisioning
        // time, so DB_USER must have CREATEDB (the postgres superuser does).
        DB_NAME            = 'meettomanage_master'
        DB_USER            = 'postgres'

        STORAGE_S3_ENDPOINT      = 'hel1.your-objectstorage.com'
        STORAGE_S3_BUCKET_NAME   = 'readernest'

        // Replace with the real public URLs. CORS must be the exact frontend origin, never '*'.
        FRONTEND_BASE_URL    = 'https://meettomanage.cloud'
        API_BASE_URL         = 'https://api.meettomanage.cloud'
        PLATFORM_ADMIN_EMAIL = 'platform-admin@meettomanage.cloud'

        DOCKER_NETWORK     = 'reader-network'
    }

    // No triggers on purpose: a push never deploys. Deploy by hand with "Build Now" in Jenkins.

    stages {

        stage('Checkout') {
            steps {
                git(
                    branch: 'main',
                    url: "${GITHUB_REPO}",
                    credentialsId: 'github'
                )
            }
        }

        stage('Quality Gate') {
            steps {
                // Runs inside the .NET SDK image: the Jenkins machine has Docker but no dotnet.
                sh 'docker build --target test -f iucs.meettomanage.api/Dockerfile .'
            }
        }

        stage('Build Docker Image') {
            steps {
                script {
                env.RELEASE_VERSION = "${env.BUILD_NUMBER}-${env.GIT_COMMIT.take(12)}"
                sh """
                    docker build \
                      --build-arg RELEASE_VERSION=${RELEASE_VERSION} \
                      --build-arg GIT_COMMIT=${GIT_COMMIT} \
                      -t ${IMAGE_NAME}:${RELEASE_VERSION} \
                      -f iucs.meettomanage.api/Dockerfile .
                """
                }
            }
        }

        stage('Create Docker Network') {
            steps {
                sh """
                    docker network inspect ${DOCKER_NETWORK} >/dev/null 2>&1 || \
                    docker network create ${DOCKER_NETWORK}
                """
            }
        }

        stage('Preserve Rollback Container') {
            steps {
                sh """
                    docker rm -f ${CONTAINER_NAME}-rollback >/dev/null 2>&1 || true
                    if docker inspect ${CONTAINER_NAME} >/dev/null 2>&1; then
                      docker stop ${CONTAINER_NAME}
                      docker rename ${CONTAINER_NAME} ${CONTAINER_NAME}-rollback
                    fi
                """
            }
        }

        stage('Run Container') {
            steps {
              script {
              // Every AI feature uses the platform's keyless Ollama endpoint. Browsers and
              // academy tenants never call that provider directly.
              def optionalCredentials = []
              // Resend (HTTP email API) is optional too: without it, mail still goes through each
              // academy's own SMTP settings, and is only logged where none are set.
              try {
                  withCredentials([string(credentialsId: 'meettomanage-resend-api-key', variable: 'RESEND_PROBE')]) {}
                  optionalCredentials << string(credentialsId: 'meettomanage-resend-api-key', variable: 'RESEND_API_KEY')
              } catch (err) {
                  echo "WARNING: credential 'meettomanage-resend-api-key' not found -- deploying without Resend email."
              }
              // Shared secret used by the mailbox/automation provider when forwarding inbound
              // replies to /api/marketing/outreach/inbound/reply. The endpoint fails closed when
              // this credential is absent, so deployments remain safe but reply sync is disabled.
              try {
                  withCredentials([string(credentialsId: 'meettomanage-outreach-webhook-secret', variable: 'OUTREACH_WEBHOOK_PROBE')]) {}
                  optionalCredentials << string(credentialsId: 'meettomanage-outreach-webhook-secret', variable: 'OUTREACH_WEBHOOK_SECRET')
              } catch (err) {
                  echo "WARNING: credential 'meettomanage-outreach-webhook-secret' not found -- inbound reply synchronization is disabled."
              }
              try {
                  withCredentials([usernamePassword(credentialsId: 'meettomanage-zoho-imap', usernameVariable: 'ZOHO_IMAP_USER_PROBE', passwordVariable: 'ZOHO_IMAP_PASS_PROBE')]) {}
                  optionalCredentials << usernamePassword(credentialsId: 'meettomanage-zoho-imap', usernameVariable: 'ZOHO_IMAP_USER', passwordVariable: 'ZOHO_IMAP_PASSWORD')
              } catch (err) {
                  echo "WARNING: credential 'meettomanage-zoho-imap' not found -- Zoho mailbox polling is disabled."
              }
              withCredentials([
                  string(credentialsId: 'meettomanage-db-password',          variable: 'DB_PASS'),
                  string(credentialsId: 'meettomanage-jwt-signing-key',      variable: 'JWT_SIGNING_KEY'),
                  string(credentialsId: 'meettomanage-s3-access-key',        variable: 'S3_ACCESS_KEY'),
                  string(credentialsId: 'meettomanage-s3-secret-key',        variable: 'S3_SECRET_KEY'),
                  string(credentialsId: 'meettomanage-ssh-password-server0', variable: 'SSH_PASS_0'),
                  string(credentialsId: 'meettomanage-platform-admin-hash',  variable: 'PLATFORM_ADMIN_HASH'),
              ] + optionalCredentials) {
                // The API runs as the image's non-root 'app' user (uid 1654) but a named volume is created root-owned,
                // so Storage__Provider=Local and the QA test-run store failed with 'Access to the path /app/uploads is denied'.
                // Hand the volume to the app user before the container starts. Idempotent and touches only this volume.
                // Also restores the owner's write bit, and says so in the log if either step fails instead of hiding it.
                sh "docker run --rm --user root --entrypoint sh -v meettomanage_uploads:/app/uploads ${IMAGE_NAME}:${RELEASE_VERSION} -c 'chown -R 1654:1654 /app/uploads && chmod -R u+rwX /app/uploads' || echo 'WARNING: could not repair the permissions of the uploads volume'"

                // Secrets are escaped so the shell (not Groovy) expands them and Jenkins masks them.
                sh """
                    docker run -d \
                      --name ${CONTAINER_NAME} \
                      --network ${DOCKER_NETWORK} \
                      -e Jwt__SigningKey="\${JWT_SIGNING_KEY}" \
                      -p 2200:8080 \
                      --restart unless-stopped \
                      -v meettomanage_uploads:/app/uploads \
                      -e Storage__Provider=Local \
                      -e Storage__LocalPath=/app/uploads \
                      -e ASPNETCORE_ENVIRONMENT=Production \
                      -e ASPNETCORE_URLS=http://+:8080 \
                      -e RELEASE_VERSION="${RELEASE_VERSION}" \
                      -e GIT_COMMIT="${GIT_COMMIT}" \
                       -e Storage__S3__Endpoint="${STORAGE_S3_ENDPOINT}" \
                      -e Storage__S3__AccessKey="\${S3_ACCESS_KEY}" \
                      -e Storage__S3__SecretKey="\${S3_SECRET_KEY}" \
                      -e Storage__S3__BucketName="${STORAGE_S3_BUCKET_NAME}" \
                      -e Monitoring__Servers__0__SshPassword="\${SSH_PASS_0}" \
                      -e HetznerAi__Enabled=true \
                      -e HetznerAi__ApiKeyRequired=false \
                      -e HetznerAi__ApiKey="" \
                      -e HetznerAi__Endpoint="https://11434-agrd4wlfnbcaftkxecb3igchtq.instabox.tech/v1" \
                      -e HetznerAi__Model="qwen3.5:4b" \
                      -e HetznerAi__FallbackModel="" \
                      -e HetznerAi__Marketing__Enabled=true \
                      -e HetznerAi__Marketing__ApiKeyRequired=false \
                      -e HetznerAi__Marketing__Endpoint="https://11434-agrd4wlfnbcaftkxecb3igchtq.instabox.tech/v1" \
                      -e HetznerAi__Marketing__Model="qwen3.5:4b" \
                      -e Resend__ApiKey="\${RESEND_API_KEY:-}" \
                      -e Resend__From="Meet to Manage <notifications@meettomanage.cloud>" \
                      -e Marketing__LeadAlertEmail="deepanvijayasarathi32@gmail.com" \
                      -e Seed__MarketingEmail="marketing@meettomanage.cloud" \
                      -e Seed__MarketingPin="\${MARKETING_SEED_PIN:-}" \
                      -e MultiTenancy__Enabled=true \
                      -e SaasBilling__SignupEnabled=true \
                      -e ConnectionStrings__MasterDb="Host=${DB_HOST};Port=${DB_PORT};Database=${DB_NAME};Username=${DB_USER};Password=\${DB_PASS}" \
                      -e ConnectionStrings__TenantServer="Host=${DB_HOST};Port=${DB_PORT};Database=postgres;Username=${DB_USER};Password=\${DB_PASS};Maximum Pool Size=20" \
                      -e MultiTenancy__PlatformAdmin__Email="${PLATFORM_ADMIN_EMAIL}" \
                      -e MultiTenancy__PlatformAdmin__PasswordHash="\${PLATFORM_ADMIN_HASH}" \
                      -e Database__MigrateOnStartup=true \
                      -e Frontend__BaseUrl="${FRONTEND_BASE_URL}" \
                      -e Api__BaseUrl="${API_BASE_URL}" \
                      -e Cors__AllowedOrigins__0="${FRONTEND_BASE_URL}" \
                      ${IMAGE_NAME}:${RELEASE_VERSION}
                """
              }
              }
            }
        }

        stage('Verify Deployment') {
            steps {
                sh """
                    for attempt in \$(seq 1 30); do
                      curl --fail --silent http://127.0.0.1:2200/health/ready >/dev/null && break
                      test "\${attempt}" -eq 30 && { docker logs --tail 100 ${CONTAINER_NAME}; exit 1; }
                      sleep 2
                    done
                    docker ps | grep ${CONTAINER_NAME}
                    docker logs --tail 50 ${CONTAINER_NAME}
                    # Every upload needs the app user to be able to write here; list whatever it cannot.
                    docker exec ${CONTAINER_NAME} sh -c 'id; ls -ldn /app/uploads; find /app/uploads ! -writable | head -20' || true
                    # Liveness proves the process started; readiness proves the master DB is usable.
                    HEALTH_JSON=\$(curl --fail --silent --show-error http://127.0.0.1:2200/health/ready)
                    echo "\${HEALTH_JSON}"
                    echo "\${HEALTH_JSON}" | grep -F '"version":"${RELEASE_VERSION}"'
                    echo "\${HEALTH_JSON}" | grep -F '"commit":"${GIT_COMMIT}"'
                    curl --fail --silent --dump-header - --output /dev/null http://127.0.0.1:2200/health/ready | grep -iF 'cache-control: no-store'
                    PUBLIC_HEALTH=\$(curl --fail --silent --show-error ${API_BASE_URL}/health/ready)
                    echo "\${PUBLIC_HEALTH}" | grep -F '"version":"${RELEASE_VERSION}"'
                    echo "\${PUBLIC_HEALTH}" | grep -F '"commit":"${GIT_COMMIT}"'
                    docker tag ${IMAGE_NAME}:${RELEASE_VERSION} ${IMAGE_NAME}:latest
                    docker rm -f ${CONTAINER_NAME}-rollback >/dev/null 2>&1 || true
                """
            }
        }
    }

    post {
        success {
            echo '✅ ReaderNest Backend deployed successfully on port 2200'
        }

        failure {
            echo '❌ Deployment failed. Check Jenkins console logs.'
            sh """
                # Restore the exact previous container, including its original secrets,
                # network and restart policy. This also covers docker-run failures.
                if docker inspect ${CONTAINER_NAME}-rollback >/dev/null 2>&1; then
                  docker rm -f ${CONTAINER_NAME} >/dev/null 2>&1 || true
                  docker rename ${CONTAINER_NAME}-rollback ${CONTAINER_NAME}
                  docker start ${CONTAINER_NAME}
                fi
            """
        }

        always {
            cleanWs()
        }
    }
}

// ---------------------------------------------------------------------------------------
// Jenkins setup required (one-time): Manage Jenkins -> Credentials -> Global -> Add
// Kind = "Secret text" for each ID below. Real values are NOT stored in this repo.
//
//   meettomanage-db-password           (Postgres password for DB_USER)
//   meettomanage-jwt-signing-key       (>= 32 bytes; rotating it invalidates all sessions)
//   meettomanage-s3-access-key
//   meettomanage-s3-secret-key
//   meettomanage-ssh-password-server0  (Monitoring server 0)
//   meettomanage-platform-admin-hash   (BCrypt hash from
//                                       `dotnet iucs.meettomanage.api.dll platform-password-hash`)
//   meettomanage-resend-api-key        (optional; Resend email API key, used when an
//                                       academy has no SMTP set up, e.g. new-lead alerts)
// ---------------------------------------------------------------------------------------
