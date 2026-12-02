#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>

#include <algorithm>
#include <cstdint>
#include <cwctype>
#include <filesystem>
#include <fstream>
#include <stdexcept>
#include <string>
#include <vector>

namespace fs = std::filesystem;
namespace {
constexpr char packageMagic[] = "SPRPKG01";
constexpr std::size_t packageIdLength = 64;
constexpr std::streamoff footerLength = sizeof(std::uint64_t) + packageIdLength + sizeof(packageMagic) - 1;

struct Handle {
    HANDLE value = INVALID_HANDLE_VALUE;
    ~Handle() { if (value != INVALID_HANDLE_VALUE && value != nullptr) CloseHandle(value); }
    Handle() = default;
    explicit Handle(HANDLE handle) : value(handle) {}
    Handle(const Handle &) = delete;
    Handle &operator=(const Handle &) = delete;
};

void read(std::istream &input, void *buffer, std::streamsize size)
{
    if (!input.read(static_cast<char *>(buffer), size)) throw std::runtime_error("安装包读取失败。");
}

template<class T> T readNumber(std::istream &input)
{
    T value{};
    read(input, &value, sizeof(value));
    return value;
}

fs::path executablePath()
{
    std::wstring path(32768, L'\0');
    const DWORD size = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
    if (size == 0 || size == path.size()) throw std::runtime_error("无法取得程序路径。");
    path.resize(size);
    return path;
}

bool writableRuntime(const fs::path &directory, const std::wstring &systemVolume)
{
    if (directory.root_name().native().size() != 2 || towupper(directory.native()[0]) == L'C') return false;
    if (GetDriveTypeW(directory.root_path().c_str()) != DRIVE_FIXED) return false;
    std::error_code error;
    const fs::path parent = fs::canonical(directory.parent_path(), error);
    if (error || parent.empty()) return false;
    {
        Handle handle(CreateFileW(parent.c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, nullptr));
        if (handle.value == INVALID_HANDLE_VALUE) return false;
        std::wstring path(32768, L'\0');
        const DWORD length = GetFinalPathNameByHandleW(handle.value, path.data(), static_cast<DWORD>(path.size()),
            VOLUME_NAME_GUID);
        if (length == 0 || length >= path.size() || path.find(systemVolume) == 0) return false;
    }
    fs::create_directory(directory, error);
    if (error || !fs::is_directory(directory, error)) return false;
    const DWORD attributes = GetFileAttributesW(directory.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_REPARSE_POINT) == 0;
}

fs::path runtimeRoot(const fs::path &executable)
{
    wchar_t systemVolume[64]{};
    if (!GetVolumeNameForVolumeMountPointW(L"C:\\", systemVolume, 64))
        throw std::runtime_error("无法识别系统盘。");
    const fs::path nearby = executable.parent_path() / L".spatial-runtime";
    if (writableRuntime(nearby, systemVolume)) return nearby;
    for (wchar_t drive = L'D'; drive <= L'Z'; ++drive) {
        const fs::path root(std::wstring(1, drive) + L":\\.spatial-runtime");
        if (writableRuntime(root, systemVolume)) return root;
    }
    throw std::runtime_error("需要可写的非 C 盘目录来释放程序运行文件。");
}

fs::path readEntryName(std::istream &input)
{
    const std::uint32_t length = readNumber<std::uint32_t>(input);
    if (length == 0 || length > 1024) throw std::runtime_error("安装包文件路径无效。");
    std::wstring name(length, L'\0');
    read(input, name.data(), static_cast<std::streamsize>(name.size() * sizeof(wchar_t)));
    if (name.find_first_of(L":\\") != std::wstring::npos || name.find(L'\0') != std::wstring::npos)
        throw std::runtime_error("安装包文件路径无效。");
    fs::path path(name);
    if (path.has_root_path()) throw std::runtime_error("安装包文件路径无效。");
    for (const auto &part : path)
        if (part.empty() || part == L"." || part == L"..") throw std::runtime_error("安装包文件路径无效。");
    return path;
}

void unpack(std::istream &input, const fs::path &directory, std::streamoff payloadEnd)
{
    const std::uint32_t count = readNumber<std::uint32_t>(input);
    if (count == 0 || count > 10000) throw std::runtime_error("安装包文件清单无效。");
    std::vector<char> buffer(1024 * 1024);
    for (std::uint32_t i = 0; i < count; ++i) {
        const fs::path target = directory / readEntryName(input);
        std::uint64_t remaining = readNumber<std::uint64_t>(input);
        const auto offset = input.tellg();
        if (offset < 0 || offset > payloadEnd || remaining > static_cast<std::uint64_t>(payloadEnd - offset))
            throw std::runtime_error("安装包文件超出有效范围。");
        fs::create_directories(target.parent_path());
        std::ofstream file(target, std::ios::binary);
        while (remaining > 0) {
            const auto bytes = static_cast<std::streamsize>(std::min<std::uint64_t>(remaining, buffer.size()));
            read(input, buffer.data(), bytes);
            file.write(buffer.data(), bytes);
            remaining -= bytes;
        }
        file.close();
        if (!file) throw std::runtime_error("释放运行文件失败，请检查磁盘空间与写入权限。");
    }
    if (input.tellg() != payloadEnd) throw std::runtime_error("安装包长度校验失败。");
}

fs::path prepareRuntime(const fs::path &self, const fs::path &root)
{
    std::ifstream input(self, std::ios::binary | std::ios::ate);
    const std::streamoff end = input.tellg();
    if (end < footerLength) throw std::runtime_error("安装包不完整。");
    const std::streamoff payloadEnd = end - footerLength;
    input.seekg(payloadEnd);
    const auto payloadStart = readNumber<std::uint64_t>(input);
    std::string id(packageIdLength, '\0');
    read(input, id.data(), id.size());
    char magic[sizeof(packageMagic)]{};
    read(input, magic, sizeof(magic) - 1);
    if (std::string(magic) != packageMagic || payloadStart >= static_cast<std::uint64_t>(payloadEnd) ||
        id.find_first_not_of("0123456789ABCDEF") != std::string::npos)
        throw std::runtime_error("安装包标识无效。");

    Handle lock;
    const fs::path lockPath = root / L"extract.lock";
    for (int attempt = 0; attempt < 600; ++attempt) {
        lock.value = CreateFileW(lockPath.c_str(), GENERIC_WRITE, 0, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (lock.value != INVALID_HANDLE_VALUE) break;
        if (GetLastError() != ERROR_SHARING_VIOLATION) throw std::runtime_error("无法写入运行缓存目录。");
        Sleep(100);
    }
    if (lock.value == INVALID_HANDLE_VALUE) throw std::runtime_error("等待运行文件释放超时。");
    const fs::path version = root / id;
    const fs::path program = version / L"SpatialPositionRelation.exe";
    if (!fs::exists(version)) {
        const fs::path stage = root / (L"staging-" + std::to_wstring(GetCurrentProcessId()) + L"-" + std::to_wstring(GetTickCount64()));
        if (!fs::create_directory(stage)) throw std::runtime_error("无法创建临时运行目录。");
        input.seekg(static_cast<std::streamoff>(payloadStart));
        unpack(input, stage, payloadEnd);
        fs::rename(stage, version);
    }
    if (!fs::is_regular_file(program) || !fs::is_regular_file(version / L"Unity/SpatialUnity.exe"))
        throw std::runtime_error("运行缓存不完整，请移除该版本缓存后重新打开程序。");
    return program;
}

std::wstring quoteArgument(const std::wstring &value)
{
    std::wstring result = L"\"";
    std::size_t slashes = 0;
    for (wchar_t ch : value) {
        if (ch == L'\\') { ++slashes; continue; }
        result.append(ch == L'\"' ? 2 * slashes + 1 : slashes, L'\\');
        result += ch;
        slashes = 0;
    }
    result.append(2 * slashes, L'\\');
    return result + L'"';
}

std::string readSelection(const fs::path &path)
{
    std::ifstream file(path, std::ios::binary);
    std::string value;
    std::getline(file, value);
    return value;
}

void writeSelection(const fs::path &path, const std::string &value)
{
    const fs::path temporary = path.native() + L"." + std::to_wstring(GetCurrentProcessId()) + L".tmp";
    std::ofstream file(temporary, std::ios::binary);
    file << value << '\n';
    file.close();
    if (!file || !MoveFileExW(temporary.c_str(), path.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
        throw std::runtime_error("无法保存数据目录设置。");
}

DWORD startApplication(const fs::path &program, const fs::path &root, const fs::path &legacyRoot)
{
    const fs::path runtime = program.parent_path();
    const fs::path selection = root / L"data_root.txt";
    const fs::path qtSelection = runtime / L"config/data_root.txt";
    std::string configured = readSelection(selection);
    if (configured.empty()) {
        const fs::path data = root / L"data";
        std::error_code error;
        // Keep using the previous data location when updating an existing installation.
        if (root != legacyRoot && !fs::exists(data, error) && fs::is_directory(legacyRoot, error)) {
            configured = readSelection(legacyRoot / L"data_root.txt");
            if (configured.empty() && fs::is_directory(legacyRoot / L"data", error))
                configured = (legacyRoot / L"data").u8string();
        }
        if (configured.empty()) configured = data.u8string();
    }
    if (readSelection(qtSelection) != configured) writeSelection(qtSelection, configured);

    int count = 0;
    wchar_t **arguments = CommandLineToArgvW(GetCommandLineW(), &count);
    std::wstring command = quoteArgument(program.native());
    if (arguments != nullptr) {
        for (int i = 1; i < count; ++i) command += L" " + quoteArgument(arguments[i]);
        LocalFree(arguments);
    }
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(program.c_str(), command.data(), nullptr, nullptr, FALSE, 0,
        nullptr, runtime.c_str(), &startup, &child))
        throw std::runtime_error("无法启动 Qt 界面。");
    Handle process(child.hProcess), thread(child.hThread);
    WaitForSingleObject(process.value, INFINITE);
    const std::string chosen = readSelection(qtSelection);
    if (!chosen.empty() && chosen != configured) writeSelection(selection, chosen);
    DWORD exitCode = 1;
    GetExitCodeProcess(process.value, &exitCode);
    return exitCode;
}
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    try {
        const fs::path executable = executablePath();
        const fs::path root = runtimeRoot(executable);
        const fs::path legacyRoot = executable.parent_path().parent_path() / L".spatial-runtime";
        return static_cast<int>(startApplication(prepareRuntime(executable, root), root, legacyRoot));
    } catch (const std::exception &error) {
        wchar_t message[2048]{};
        MultiByteToWideChar(CP_UTF8, 0, error.what(), -1, message, 2048);
        MessageBoxW(nullptr, message, L"空间位置关系模块启动失败", MB_OK | MB_ICONERROR);
        return 1;
    }
}
