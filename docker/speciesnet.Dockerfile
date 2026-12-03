# SpeciesNet inference server (CPU only, PyTorch only; speciesnet 5.x no longer needs TensorFlow).
# Versions match the ones SpeciesSnap was tested with.
FROM python:3.11-slim

# OpenCV (pulled in by yolov5) needs these shared libraries on slim images.
RUN apt-get update \
    && apt-get install -y --no-install-recommends libgl1 libglib2.0-0 \
    && rm -rf /var/lib/apt/lists/*

# CPU-only PyTorch first, so speciesnet does not pull the multi-GB CUDA build.
RUN pip install --no-cache-dir torch torchvision --index-url https://download.pytorch.org/whl/cpu \
    && pip install --no-cache-dir "speciesnet[server]==5.0.6" litserve==0.2.19

EXPOSE 8000
CMD ["python", "-m", "speciesnet.scripts.run_server", "--port=8000", "--timeout=180"]
