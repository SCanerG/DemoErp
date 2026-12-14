# Kalıcı Whisper sunucusu (CPU). Model bir kez belleğe yüklenir, her cümlede yeniden okunmaz.
# Kaynak sürümü, ekran kartlı Windows sürümüyle (scripts/windows/whisper-gpu.ps1) aynı tutulur.
FROM ubuntu:24.04 AS build
ARG WHISPER_VERSION=v1.8.2
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates cmake g++ make curl \
    && mkdir /whisper && curl -fsSL --retry 3 https://codeload.github.com/ggml-org/whisper.cpp/tar.gz/refs/tags/${WHISPER_VERSION} | tar xz -C /whisper --strip-components=1
# GGML_NATIVE=OFF: imaj farklı işlemcilerde de çalışsın; AVX/AVX2/FMA yine açık derlenir.
RUN cmake -S /whisper -B /whisper/build -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF -DGGML_NATIVE=OFF -DWHISPER_BUILD_TESTS=OFF \
    && cmake --build /whisper/build --target whisper-server -j4

FROM ubuntu:24.04
RUN apt-get update && apt-get install -y --no-install-recommends curl libgomp1 && rm -rf /var/lib/apt/lists/* \
    && useradd --system --uid 10001 whisper
COPY --from=build /whisper/build/bin/whisper-server /usr/local/bin/whisper-server
COPY start.sh /opt/demoerp/start.sh
USER whisper
EXPOSE 8080
ENTRYPOINT ["/bin/sh", "/opt/demoerp/start.sh"]
