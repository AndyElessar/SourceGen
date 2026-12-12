using SourceGen.Ioc.Modules;

namespace SourceGen.Ioc.Test.Modules;

/// <summary>
/// The reader never throws (Module.Json.spec, "Read rules"): damaged module info gives a format error. The inputs come
/// from a seeded random generator, so a failure repeats.
/// </summary>
public class ModuleInfoFuzzTests
{
    private static readonly string Sample = ModuleInfoSamples.Minify(ModuleInfoSamples.AllFeatures);

    private static readonly char[] Alphabet = ['{', '}', '[', ']', ',', ':', '"', (char)92, '-', '0', '1', '9', '.', 'e', 't', 'n', 'u', ' ', 'a', (char)0xD800];

    [Test]
    public async Task Read_EachTruncatedPrefix_IsAFormatError()
    {
        int failures = 0;
        for(int length = 0; length < Sample.Length; length++)
        {
            if(ModuleInfoReader.Read(Sample.Substring(0, length)).Status != ModuleInfoReadStatus.FormatError)
            {
                failures++;
            }
        }

        await Assert.That(failures).IsEqualTo(0);
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    public async Task Read_RandomMutations_NeverThrow(int seed)
    {
        Random random = new(seed);
        int success = 0;
        for(int i = 0; i < 20000; i++)
        {
            char[] text = Sample.ToCharArray();
            int changes = random.Next(1, 4);
            for(int c = 0; c < changes; c++)
            {
                text[random.Next(text.Length)] = Alphabet[random.Next(Alphabet.Length)];
            }

            ModuleInfoReadResult result = ModuleInfoReader.Read(new string(text));
            if(result.Status == ModuleInfoReadStatus.Success)
            {
                // A mutation that the reader accepts gives a model that the writer can write and the reader can read again
                await Assert.That(ModuleInfoReader.Read(ModuleInfoWriter.Write(result.Info!)).Info).IsEqualTo(result.Info);
                success++;
            }
            else
            {
                await Assert.That(result.Info).IsNull();
            }
        }

        await Assert.That(success).IsLessThan(20000);
    }

    [Test]
    public async Task Read_RandomText_NeverThrows()
    {
        Random random = new(42);
        for(int i = 0; i < 20000; i++)
        {
            char[] text = new char[random.Next(0, 40)];
            for(int c = 0; c < text.Length; c++)
            {
                text[c] = Alphabet[random.Next(Alphabet.Length)];
            }

            ModuleInfoReadResult result = ModuleInfoReader.Read(new string(text));
            await Assert.That(result.Status).IsNotEqualTo(ModuleInfoReadStatus.Success);
        }
    }
}
