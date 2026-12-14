# Ses tanıma sunucusu, ekran kartında (NVIDIA CUDA). docker/whisper/Dockerfile'ın (CPU) Linux GPU karşılığıdır;
# Windows'taki scripts/windows/whisper-gpu.ps1 ile aynı sürüm ve CUDA 12.4 (550 ve üstü NVIDIA sürücüsü yeter).
# Yalnız RTX 30xx (86) ve RTX 40xx (89) için derlenir; derleme bu yüzden kısa sürer. Başka kart için CUDA_ARCH değiştirin.
ARG CUDA_VERSION=12.4.1
FROM nvidia/cuda:${CUDA_VERSION}-devel-ubuntu22.04 AS build
ARG WHISPER_VERSION=v1.8.2
ARG CUDA_ARCH="86;89"
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates cmake g++ make curl \
    && mkdir /whisper && curl -fsSL --retry 3 https://codeload.github.com/ggml-org/whisper.cpp/tar.gz/refs/tags/${WHISPER_VERSION} | tar xz -C /whisper --strip-components=1
# Derleme makinesinde ekran kartı yok: bağlama için CUDA'nın taslak (stub) libcuda'sı kullanılır.
ENV LIBRARY_PATH=/usr/local/cuda/lib64/stubs
RUN cmake -S /whisper -B /whisper/build -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF -DGGML_NATIVE=OFF -DWHISPER_BUILD_TESTS=OFF \
      -DGGML_CUDA=ON -DCMAKE_CUDA_ARCHITECTURES="${CUDA_ARCH}" -DCMAKE_EXE_LINKER_FLAGS="-L/usr/local/cuda/lib64/stubs" \
    && cmake --build /whisper/build --target whisper-server -j"$(nproc)"

FROM nvidia/cuda:${CUDA_VERSION}-runtime-ubuntu22.04
RUN apt-get update && apt-get install -y --no-install-recommends curl libgomp1 && rm -rf /var/lib/apt/lists/* \
    && useradd --system --uid 10001 whisper
COPY --from=build /whisper/build/bin/whisper-server /usr/local/bin/whisper-server
COPY start.sh /opt/demoerp/start.sh
USER whisper
ENTRYPOINT ["/bin/sh", "/opt/demoerp/start.sh"]
