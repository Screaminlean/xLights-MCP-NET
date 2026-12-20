# Third-party notices

xLights-MCP-NET is licensed under the MIT License (see `LICENSE`), except for the two resampler libraries described below. It includes or derives from the following work.

## XLightsMcp.Soxr (GNU LGPL 2.1 or later)

`XLightsMcp.Soxr.dll` is a C# port of the SoX Resampler Library (libsoxr 0.1.3), used so that resampled audio matches librosa's default resampler. Because it is derived from libsoxr, this library alone is licensed under the GNU Lesser General Public License, version 2.1 or any later version.
The full licence text is in `COPYING.LGPL`, shipped beside the DLL.

    SoX Resampler Library  Copyright (c) 2007-18 robs@users.sourceforge.net
    C# port                Copyright (c) 2026 Screaminlean

The library's complete source code is in the `XLightsMcp.Soxr` folder of this project's source.
It is shipped as a separate file beside the executable, not bundled into it, so you can replace it with your own modified build: build `XLightsMcp.Soxr` with the same assembly name and public API, and put your `XLightsMcp.Soxr.dll` in its place.

libsoxr: https://sourceforge.net/projects/soxr/

## XLightsMcp.Swr (GNU LGPL 2.1 or later)

`XLightsMcp.Swr.dll` is a C# port of part of FFmpeg 9.0.2's libswresample: the default downmix to mono, the resampler and the conversion to 16-bit samples. It is used so that audio prepared for lyrics transcription matches what FFmpeg gives Whisper. Because it is derived from libswresample, this library alone is licensed under the GNU Lesser General Public License, version 2.1 or any later version.
The full licence text is in `COPYING.Swr.LGPL`, shipped beside the DLL.

    libswresample  Copyright (c) 2004-2026 Michael Niedermayer and the FFmpeg developers
    C# port        Copyright (c) 2026 Screaminlean

The library's complete source code is in the `XLightsMcp.Swr` folder of this project's source.
It is shipped as a separate file beside the executable, not bundled into it, so you can replace it with your own modified build: build `XLightsMcp.Swr` with the same assembly name and public API, and put your `XLightsMcp.Swr.dll` in its place.

FFmpeg: https://ffmpeg.org/

## xLights MCP Server (MIT)

This program is a port of the xLights MCP Server, a Python project, and reproduces its behaviour and output formats.

    MIT License

    Copyright (c) 2026 John Breault

    Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
    associated documentation files (the "Software"), to deal in the Software without restriction,
    including without limitation the rights to use, copy, modify, merge, publish, distribute,
    sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in all copies or
    substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
    NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
    NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
    DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT
    OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

## librosa (ISC)

The audio analysis ports algorithms from librosa 1.0.0 so that its results match the Python server's: onset strength, tempo estimation and beat tracking, the mel and chroma filter banks, HPSS, spectralfeatures and audio loading.

    ISC License

    Copyright (c) 2013--2026, librosa development team.

    Permission to use, copy, modify, and/or distribute this software for any
    purpose with or without fee is hereby granted, provided that the above
    copyright notice and this permission notice appear in all copies.

    THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
    WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
    MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
    ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
    WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
    ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
    OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.

librosa: https://github.com/librosa/librosa

## Demucs (MIT)

Stem separation ports the inference code of Demucs 4.1.0's hybrid transformer model (htdemucs): the model, the spectrogram it works on, and the way songs are split into overlapping segments and blended.

    MIT License

    Copyright (c) Meta Platforms, Inc. and affiliates.

    Permission is hereby granted, free of charge, to any person obtaining a copy
    of this software and associated documentation files (the "Software"), to deal
    in the Software without restriction, including without limitation the rights
    to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
    copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in all
    copies or substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
    IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
    FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
    AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
    LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
    SOFTWARE.

The trained model weights are not part of this program. They are downloaded on first use from the Demucs author's Hugging Face page, as Demucs itself does. The Demucs authors state that the weights' licence is unclear, because some of the training data was only licensed for research.

Demucs: https://github.com/adefossez/demucs

## julius (MIT)

Before separating, songs are brought to the model's sample rate with a port of julius 0.2.8's `resample_frac`, as Demucs does.

    MIT License

    Copyright 2020 Alexandre Défossez

    Permission is hereby granted, free of charge, to any person obtaining a copy of this software and
    associated documentation files (the "Software"), to deal in the Software without restriction,
    including without limitation the rights to use, copy, modify, merge, publish, distribute,
    sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in all copies or
    substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT
    NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
    NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
    DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

julius: https://github.com/adefossez/julius

## OpenAI Whisper and tiktoken (MIT)

Lyrics port the inference code of openai-whisper 20250625: the model, its log-mel spectrogram, its tokenizer, and its transcription loop with word timings. The tokenizer's vocabulary, `multilingual.tiktoken`, is included in the program unchanged, and its byte-pair encoding follows tiktoken's.

openai-whisper:

    MIT License

    Copyright (c) 2022 OpenAI

    Permission is hereby granted, free of charge, to any person obtaining a copy
    of this software and associated documentation files (the "Software"), to deal
    in the Software without restriction, including without limitation the rights
    to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
    copies of the Software, and to permit persons to whom the Software is
    furnished to do so, subject to the following conditions:

    The above copyright notice and this permission notice shall be included in all
    copies or substantial portions of the Software.

    THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
    IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
    FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
    AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
    LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
    OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
    SOFTWARE.

tiktoken: the same licence, Copyright (c) 2022 OpenAI, Shantanu Jain.

The trained model weights are not part of this program. They are downloaded on first use from OpenAI's Hugging Face page (openai/whisper-base), which holds the same weights openai-whisper downloads. OpenAI releases the Whisper weights under the MIT licence.

openai-whisper: https://github.com/openai/whisper
tiktoken: https://github.com/openai/tiktoken

## zlib (zlib License)

`ZlibDeflate.cs` is an altered C# port of zlib 1.3.2's deflate compressor at its default level. It only measures how large zlib's output would be, which Whisper's transcription loop checks; it is not the original zlib.

    Copyright (C) 1995-2026 Jean-loup Gailly and Mark Adler

    This software is provided 'as-is', without any express or implied
    warranty.  In no event will the authors be held liable for any damages
    arising from the use of this software.

    Permission is granted to anyone to use this software for any purpose,
    including commercial applications, and to alter it and redistribute it
    freely, subject to the following restrictions:

    1. The origin of this software must not be misrepresented; you must not
       claim that you wrote the original software. If you use this software
       in a product, an acknowledgment in the product documentation would be
       appreciated but is not required.
    2. Altered source versions must be plainly marked as such, and must not be
       misrepresented as being the original software.
    3. This notice may not be removed or altered from any source distribution.

    Jean-loup Gailly        Mark Adler
    jloup@gzip.org          madler@alumni.caltech.edu

zlib: https://zlib.net/

## NLayer (MIT)

MP3 frames are decoded with NLayer, Copyright (c) Mark Heath and Andrew Ward, licensed under the MIT License. https://github.com/naudio/NLayer

## Model Context Protocol C# SDK (Apache 2.0)

The MCP server uses the ModelContextProtocol package, © Model Context Protocol a Series of LF Projects, LLC, licensed under the Apache License, Version 2.0.
https://www.apache.org/licenses/LICENSE-2.0

## .NET (MIT)

The published executable includes the .NET runtime and Microsoft.Extensions libraries, © .NET
Foundation and Contributors, licensed under the MIT License. https://github.com/dotnet runtime

## Formats and behaviour followed

MP3 gapless trimming follows the LAME tag format and the behaviour of mpg123 (the decoder librosa
reaches through libsndfile), so that decoded audio has the same length and alignment. This is an
independent C# implementation written with mpg123 as a reference for which header fields it reads and
how it trims; no mpg123 code is included.

Some numerical steps reproduce the results of NumPy and SciPy functions that librosa calls, such as
NumPy's pairwise summation, SciPy's Hann window and its reflecting median filter. These are independent
C# implementations of the documented behaviour; no NumPy or SciPy code is included.
