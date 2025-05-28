using System;

public class BlockedException : Exception
{
    public string BlockReason { get; set; }

    public BlockedException(string message, string blockReason) : base(message)
    {
        BlockReason = blockReason;
    }
} 